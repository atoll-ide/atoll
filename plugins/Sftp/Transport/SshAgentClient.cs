using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace SftpPlugin.Transport;

/// <summary>A key the agent holds: its public part and the comment (usually the file it came from).</summary>
public sealed record AgentIdentity(byte[] KeyBlob, string Comment)
{
    /// <summary>"ssh-ed25519", "ssh-rsa", "ecdsa-sha2-nistp256"… — the first string of the key blob.</summary>
    public string KeyType => SshAgentClient.ReadString(KeyBlob, 0, out _) is { } type ? Encoding.ASCII.GetString(type) : "";
}

/// <summary>The agent is not running, refused, or answered something unexpected.</summary>
public sealed class SshAgentException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// Talks to an SSH agent (draft-miller-ssh-agent): lists its keys and asks it to sign. The private key
/// never leaves the agent. On Windows the agent of the built-in OpenSSH listens on the pipe
/// <c>\\.\pipe\openssh-ssh-agent</c>; <c>SSH_AUTH_SOCK</c> may name another pipe, as for ssh.exe.
/// </summary>
public sealed class SshAgentClient
{
    private const byte Failure = 5;
    private const byte RequestIdentities = 11;
    private const byte IdentitiesAnswer = 12;
    private const byte SignRequest = 13;
    private const byte SignResponse = 14;

    /// <summary>Flags of a sign request: which hash an RSA key signs with.</summary>
    public const uint RsaSha256 = 2;
    public const uint RsaSha512 = 4;

    /// <summary>Longest answer we accept (the agent's own limit is 256 KB).</summary>
    private const int MaxMessage = 256 * 1024;

    private readonly Func<Stream> _open;

    /// <param name="open">Opens a fresh connection to the agent; each request uses its own.</param>
    public SshAgentClient(Func<Stream> open) => _open = open;

    public static SshAgentClient Windows() => new(OpenPipe);

    /// <summary>The pipe from <c>SSH_AUTH_SOCK</c> if it names one, otherwise the Windows OpenSSH agent.</summary>
    public static string PipeName()
    {
        var sock = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
        const string prefix = @"\\.\pipe\";
        return sock is not null && sock.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && sock.Length > prefix.Length
            ? sock[prefix.Length..]
            : "openssh-ssh-agent";
    }

    private static Stream OpenPipe()
    {
        var pipe = new NamedPipeClientStream(".", PipeName(), PipeDirection.InOut);
        try
        {
            pipe.Connect(2000);
            return pipe;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            pipe.Dispose();
            throw new SshAgentException("ssh-agent не запущен (служба «OpenSSH Authentication Agent» в Windows по умолчанию выключена)", ex);
        }
    }

    public IReadOnlyList<AgentIdentity> ListIdentities()
    {
        var answer = Exchange([RequestIdentities]);
        if (answer[0] != IdentitiesAnswer)
        {
            throw new SshAgentException($"ssh-agent не выдал список ключей (ответ {answer[0]})");
        }

        var offset = 1;
        var count = ReadUInt32(answer, ref offset);
        var keys = new List<AgentIdentity>();
        for (var i = 0; i < count; i++)
        {
            var blob = ReadString(answer, offset, out offset) ?? throw Broken();
            var comment = ReadString(answer, offset, out offset) ?? throw Broken();
            keys.Add(new AgentIdentity(blob, Encoding.UTF8.GetString(comment)));
        }

        return keys;
    }

    /// <summary>The signature as SSH sends it: string algorithm name + string signature bytes.</summary>
    public byte[] Sign(byte[] keyBlob, byte[] data, uint flags)
    {
        using var request = new MemoryStream();
        request.WriteByte(SignRequest);
        WriteString(request, keyBlob);
        WriteString(request, data);
        WriteUInt32(request, flags);

        var answer = Exchange(request.ToArray());
        if (answer[0] == Failure)
        {
            throw new SshAgentException("ssh-agent отказался подписать (ключ удалён из агента или требует подтверждения)");
        }

        if (answer[0] != SignResponse)
        {
            throw new SshAgentException($"ssh-agent ответил не подписью (ответ {answer[0]})");
        }

        return ReadString(answer, 1, out _) ?? throw Broken();
    }

    private byte[] Exchange(byte[] message)
    {
        using var stream = _open();
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)message.Length);
        stream.Write(header);
        stream.Write(message);
        stream.Flush();

        ReadExactly(stream, header);
        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length is 0 or > MaxMessage)
        {
            throw Broken();
        }

        var answer = new byte[length];
        ReadExactly(stream, answer);
        return answer;
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        try
        {
            stream.ReadExactly(buffer);
        }
        catch (EndOfStreamException ex)
        {
            throw new SshAgentException("ssh-agent закрыл соединение, не ответив", ex);
        }
    }

    private static SshAgentException Broken() => new("ssh-agent прислал повреждённый ответ");

    internal static byte[]? ReadString(byte[] data, int offset, out int next)
    {
        next = offset;
        if (offset + 4 > data.Length)
        {
            return null;
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
        if (length > data.Length - offset - 4)
        {
            return null;
        }

        next = offset + 4 + (int)length;
        return data.AsSpan(offset + 4, (int)length).ToArray();
    }

    private static uint ReadUInt32(byte[] data, ref int offset)
    {
        if (offset + 4 > data.Length)
        {
            throw Broken();
        }

        var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
        offset += 4;
        return value;
    }

    internal static void WriteString(Stream stream, byte[] value)
    {
        WriteUInt32(stream, (uint)value.Length);
        stream.Write(value);
    }

    internal static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}

/// <summary>
/// The agent's keys as SSH.NET wants them for public key login: each key offers the algorithms it can
/// sign with (an RSA key: rsa-sha2-512 and rsa-sha2-256; SHA-1 "ssh-rsa" is not offered), and signing
/// is done by the agent.
/// </summary>
public sealed class AgentKeySource : IPrivateKeySource
{
    public AgentKeySource(SshAgentClient agent, AgentIdentity identity)
    {
        Identity = identity;
        HostKeyAlgorithms = identity.KeyType == "ssh-rsa"
            ? [new AgentHostAlgorithm("rsa-sha2-512", agent, identity, SshAgentClient.RsaSha512),
               new AgentHostAlgorithm("rsa-sha2-256", agent, identity, SshAgentClient.RsaSha256)]
            : [new AgentHostAlgorithm(identity.KeyType, agent, identity, 0)];
    }

    public AgentIdentity Identity { get; }

    public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }

    /// <summary>Every key the agent holds; throws <see cref="SshAgentException"/> when there is none or no agent.</summary>
    public static AgentKeySource[] All(SshAgentClient agent)
    {
        var keys = agent.ListIdentities();
        if (keys.Count == 0)
        {
            throw new SshAgentException("в ssh-agent нет ключей — добавьте ключ командой ssh-add");
        }

        return keys.Select(k => new AgentKeySource(agent, k)).ToArray();
    }

    private sealed class AgentHostAlgorithm(string name, SshAgentClient agent, AgentIdentity identity, uint flags) : HostAlgorithm(name)
    {
        public override byte[] Data => identity.KeyBlob;

        public override byte[] Sign(byte[] data) => agent.Sign(identity.KeyBlob, data, flags);

        public override bool VerifySignature(byte[] data, byte[] signature) =>
            throw new NotSupportedException("only for signing our own login");
    }
}
