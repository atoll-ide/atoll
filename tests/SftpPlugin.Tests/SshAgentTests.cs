using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using SftpPlugin.Transport;

namespace SftpPlugin.Tests;

/// <summary>
/// An agent in memory that speaks draft-miller-ssh-agent and signs with a real SSH.NET key, so the
/// signatures can be checked by SSH.NET itself.
/// </summary>
internal sealed class FakeAgent
{
    private readonly List<(PrivateKeyFile Key, string Comment)> _keys = new();

    public bool RefuseToSign { get; set; }

    public List<uint> SignFlags { get; } = new();

    public PrivateKeyFile AddEcdsaKey(string comment)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(ecdsa.ExportECPrivateKeyPem())));
        _keys.Add((key, comment));
        return key;
    }

    public SshAgentClient Client() => new(() => new Exchange(this));

    private byte[] Answer(byte[] request)
    {
        using var answer = new MemoryStream();
        switch (request[0])
        {
            case 11:
                answer.WriteByte(12);
                SshAgentClient.WriteUInt32(answer, (uint)_keys.Count);
                foreach (var (key, comment) in _keys)
                {
                    SshAgentClient.WriteString(answer, key.HostKeyAlgorithms.First().Data);
                    SshAgentClient.WriteString(answer, Encoding.UTF8.GetBytes(comment));
                }

                break;
            case 13:
                var blob = SshAgentClient.ReadString(request, 1, out var next)!;
                var data = SshAgentClient.ReadString(request, next, out next)!;
                SignFlags.Add(BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(next)));
                var algorithm = _keys.Select(k => k.Key.HostKeyAlgorithms.First()).FirstOrDefault(a => a.Data.SequenceEqual(blob));
                if (algorithm is null || RefuseToSign)
                {
                    answer.WriteByte(5);
                }
                else
                {
                    answer.WriteByte(14);
                    SshAgentClient.WriteString(answer, algorithm.Sign(data));
                }

                break;
            default:
                answer.WriteByte(5);
                break;
        }

        return answer.ToArray();
    }

    /// <summary>One connection: collects the request, answers on the first read.</summary>
    private sealed class Exchange(FakeAgent agent) : Stream
    {
        private readonly MemoryStream _request = new();
        private MemoryStream? _response;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _request.Write(buffer, offset, count);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_response is null)
            {
                var bytes = _request.ToArray();
                var length = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                Assert.Equal(bytes.Length - 4, (int)length);
                var answer = agent.Answer(bytes[4..]);
                _response = new MemoryStream();
                SshAgentClient.WriteString(_response, answer);
                _response.Position = 0;
            }

            return _response.Read(buffer, offset, count);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

public sealed class SshAgentTests
{
    [Fact]
    public void Lists_keys_with_type_and_comment()
    {
        var agent = new FakeAgent();
        agent.AddEcdsaKey("ivan@laptop");

        var key = Assert.Single(agent.Client().ListIdentities());
        Assert.Equal("ecdsa-sha2-nistp256", key.KeyType);
        Assert.Equal("ivan@laptop", key.Comment);
    }

    [Fact]
    public void Signature_from_the_agent_is_valid_for_ssh_net()
    {
        var agent = new FakeAgent();
        var real = agent.AddEcdsaKey("k");
        var source = Assert.Single(AgentKeySource.All(agent.Client()));
        var algorithm = Assert.Single(source.HostKeyAlgorithms);
        var data = Encoding.ASCII.GetBytes("session id + userauth request");

        Assert.Equal("ecdsa-sha2-nistp256", algorithm.Name);
        Assert.Equal(real.HostKeyAlgorithms.First().Data, algorithm.Data);
        Assert.True(real.HostKeyAlgorithms.First().VerifySignature(data, algorithm.Sign(data)));
        Assert.Equal([0u], agent.SignFlags);
    }

    [Fact]
    public void Empty_agent_and_refusal_are_explained()
    {
        var agent = new FakeAgent();
        Assert.Contains("ssh-add", Assert.Throws<SshAgentException>(() => AgentKeySource.All(agent.Client())).Message);

        agent.AddEcdsaKey("k");
        agent.RefuseToSign = true;
        var algorithm = AgentKeySource.All(agent.Client())[0].HostKeyAlgorithms.First();
        Assert.Contains("отказался", Assert.Throws<SshAgentException>(() => algorithm.Sign([1, 2, 3])).Message);
    }

    [Fact]
    public void Rsa_key_offers_sha2_algorithms_with_their_flags()
    {
        using var blob = new MemoryStream();
        SshAgentClient.WriteString(blob, Encoding.ASCII.GetBytes("ssh-rsa"));
        var source = new AgentKeySource(new FakeAgent().Client(), new AgentIdentity(blob.ToArray(), "rsa"));

        Assert.Equal(["rsa-sha2-512", "rsa-sha2-256"], source.HostKeyAlgorithms.Select(a => a.Name));
    }

    [Fact]
    public void Broken_answer_is_an_agent_error_not_a_crash()
    {
        var client = new SshAgentClient(() => new MemoryStream([0, 0, 0, 9, 12, 0, 0, 0, 1, 0, 0, 0, 99]));
        Assert.Throws<SshAgentException>(() => client.ListIdentities());
    }

    [Fact]
    public void Missing_agent_says_how_to_start_it()
    {
        var name = "ide-test-no-agent-" + Guid.NewGuid().ToString("N");
        var before = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
        Environment.SetEnvironmentVariable("SSH_AUTH_SOCK", @"\\.\pipe\" + name);
        try
        {
            Assert.Equal(name, SshAgentClient.PipeName());
            Assert.Contains("не запущен", Assert.Throws<SshAgentException>(() => SshAgentClient.Windows().ListIdentities()).Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SSH_AUTH_SOCK", before);
        }
    }
}
