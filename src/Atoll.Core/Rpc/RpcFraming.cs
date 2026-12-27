using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Core.Rpc;

/// <summary>How JSON-RPC messages are separated on a stream.</summary>
[PluginApi]
public enum RpcFramingKind
{
    /// <summary>The LSP base protocol: "Content-Length: N" headers (language servers, our extensions).</summary>
    ContentLength,

    /// <summary>One message per line, "\n" after each (ACP agents, MCP over stdio).</summary>
    Lines,
}

/// <summary>
/// The LSP base protocol framing, used for language servers and our extensions: each message is "Content-Length: N\r\n" (plus optional other headers),
/// an empty line, then N bytes of UTF-8 JSON. <see cref="LineMessageReader"/> reads the other kind (one message per line).
/// </summary>
public static class RpcFraming
{
    public static byte[] Frame(byte[] json)
    {
        var header = Encoding.ASCII.GetBytes($"Content-Length: {json.Length}\r\n\r\n");
        var message = new byte[header.Length + json.Length];
        header.CopyTo(message, 0);
        json.CopyTo(message, header.Length);
        return message;
    }

    /// <summary>
    /// A message for <paramref name="kind"/>. For <see cref="RpcFramingKind.Lines"/> the JSON must have no raw
    /// line breaks — System.Text.Json writes none unless asked to indent (breaks inside strings are escaped).
    /// </summary>
    public static byte[] Frame(byte[] json, RpcFramingKind kind)
    {
        if (kind == RpcFramingKind.ContentLength)
        {
            return Frame(json);
        }

        var message = new byte[json.Length + 1];
        json.CopyTo(message, 0);
        message[^1] = (byte)'\n';
        return message;
    }

    /// <summary>Reads the next message body, or null at the end of the stream.</summary>
    public static async Task<byte[]?> ReadMessageAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var length = -1;
        while (true)
        {
            var line = await ReadHeaderLineAsync(stream, cancellationToken);
            if (line is null)
            {
                return null;
            }

            if (line.Length == 0)
            {
                if (length >= 0)
                {
                    break; // end of headers
                }

                continue; // stray empty line before headers
            }

            const string name = "Content-Length:";
            if (line.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line.AsSpan(name.Length).Trim(), out var parsed))
            {
                length = parsed;
            }
        }

        var body = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(body.AsMemory(read, length - read), cancellationToken);
            if (n == 0)
            {
                return null;
            }

            read += n;
        }

        return body;
    }

    private static async Task<string?> ReadHeaderLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(one.AsMemory(0, 1), cancellationToken);
            if (n == 0)
            {
                return null;
            }

            if (one[0] == '\n')
            {
                var text = Encoding.ASCII.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
                return text.TrimEnd('\r');
            }

            bytes.WriteByte(one[0]);
        }
    }
}

/// <summary>
/// Reads messages written one per line (<see cref="RpcFramingKind.Lines"/>). Buffered: a message with a
/// whole file in it (an agent reading or writing one) is found with a few reads, not one per byte.
/// "\r\n" is accepted, empty lines are skipped.
/// </summary>
public sealed class LineMessageReader
{
    private readonly Stream _stream;
    private byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    public LineMessageReader(Stream stream) => _stream = stream;

    /// <summary>The next message body, or null at the end of the stream (an unfinished last line counts as a message).</summary>
    public async Task<byte[]?> ReadMessageAsync(CancellationToken cancellationToken = default)
    {
        var scanned = _start;
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', scanned, _end - scanned);
            if (newline >= 0)
            {
                var lineEnd = newline > _start && _buffer[newline - 1] == '\r' ? newline - 1 : newline;
                var body = _buffer.AsSpan(_start, lineEnd - _start).ToArray();
                _start = newline + 1;
                scanned = _start;
                if (body.Length > 0)
                {
                    return body;
                }

                continue; // empty line
            }

            MakeRoom();
            scanned = _end; // nothing before the end has a line break
            var n = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
            if (n == 0)
            {
                if (_end > _start)
                {
                    var rest = _buffer.AsSpan(_start, _end - _start).ToArray();
                    _start = _end;
                    return rest;
                }

                return null;
            }

            _end += n;
        }
    }

    /// <summary>Moves the unread part to the front, and grows the buffer when it is full of one long line.</summary>
    private void MakeRoom()
    {
        if (_start > 0)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }

        if (_end == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
    }
}
