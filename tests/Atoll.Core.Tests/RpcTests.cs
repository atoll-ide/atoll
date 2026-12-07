using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Atoll.Core.Rpc;
using Xunit;

namespace Atoll.Core.Tests;

public class RpcFramingTests
{
    [Fact]
    public async Task Frames_AreReadBack_IncludingUtf8_AndExtraHeaders()
    {
        var first = Encoding.UTF8.GetBytes("{\"a\":\"привет\"}");
        var second = Encoding.UTF8.GetBytes("{\"b\":2}");
        var stream = new MemoryStream();
        stream.Write(RpcFraming.Frame(first));
        stream.Write(Encoding.ASCII.GetBytes($"Content-Length: {second.Length}\r\nContent-Type: application/vscode-jsonrpc; charset=utf-8\r\n\r\n"));
        stream.Write(second);
        stream.Position = 0;

        Assert.Equal(first, await RpcFraming.ReadMessageAsync(stream));
        Assert.Equal(second, await RpcFraming.ReadMessageAsync(stream));
        Assert.Null(await RpcFraming.ReadMessageAsync(stream));
    }

    [Fact]
    public async Task Lines_are_read_back_with_crlf_empty_lines_and_an_unfinished_last_line()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":\"привет\"}\n\r\n\n{\"b\":2}\r\n{\"c\":3}"));
        var reader = new LineMessageReader(stream);

        Assert.Equal("{\"a\":\"привет\"}", Encoding.UTF8.GetString((await reader.ReadMessageAsync())!));
        Assert.Equal("{\"b\":2}", Encoding.UTF8.GetString((await reader.ReadMessageAsync())!));
        Assert.Equal("{\"c\":3}", Encoding.UTF8.GetString((await reader.ReadMessageAsync())!));
        Assert.Null(await reader.ReadMessageAsync());
    }

    [Fact]
    public async Task A_line_longer_than_the_buffer_and_lines_split_across_reads()
    {
        var big = "{\"text\":\"" + new string('x', 300_000) + "\"}";
        var pipe = new System.IO.Pipelines.Pipe();
        var reader = new LineMessageReader(pipe.Reader.AsStream());

        var writing = Task.Run(async () =>
        {
            var bytes = Encoding.UTF8.GetBytes(big + "\n{\"n\":1}\n");
            for (var i = 0; i < bytes.Length; i += 7_000) // many small writes: messages arrive in pieces
            {
                await pipe.Writer.WriteAsync(bytes.AsMemory(i, Math.Min(7_000, bytes.Length - i)));
            }

            await pipe.Writer.CompleteAsync();
        });

        Assert.Equal(big, Encoding.UTF8.GetString((await reader.ReadMessageAsync())!));
        Assert.Equal("{\"n\":1}", Encoding.UTF8.GetString((await reader.ReadMessageAsync())!));
        Assert.Null(await reader.ReadMessageAsync());
        await writing;
    }

    [Fact]
    public void A_line_frame_ends_with_one_newline_and_has_no_other()
    {
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { text = "две\nстроки" });

        var frame = RpcFraming.Frame(json, RpcFramingKind.Lines);

        Assert.Equal((byte)'\n', frame[^1]);
        Assert.Equal(1, frame.Count(b => b == '\n'));
    }
}

public sealed class RpcConnectionLinesTests : IDisposable
{
    private readonly RpcConnection _client;
    private readonly RpcConnection _agent;

    public RpcConnectionLinesTests()
    {
        var toAgent = new AnonymousPipeServerStream(PipeDirection.Out);
        var agentIn = new AnonymousPipeClientStream(PipeDirection.In, toAgent.ClientSafePipeHandle);
        var toClient = new AnonymousPipeServerStream(PipeDirection.Out);
        var clientIn = new AnonymousPipeClientStream(PipeDirection.In, toClient.ClientSafePipeHandle);
        _client = new RpcConnection(clientIn, toAgent, RpcFramingKind.Lines);
        _agent = new RpcConnection(agentIn, toClient, RpcFramingKind.Lines);
    }

    public void Dispose()
    {
        _client.Dispose();
        _agent.Dispose();
    }

    [Fact]
    public async Task Requests_and_notifications_work_one_message_per_line()
    {
        var wait = TimeSpan.FromSeconds(30);
        var update = new TaskCompletionSource<string>();
        _client.NotificationReceived += (method, p) => update.TrySetResult(method + ":" + p.GetProperty("text").GetString());
        _agent.RequestHandler = (method, p) =>
        {
            _agent.Notify("session/update", new { text = "первая\nвторая" });
            return new { echo = p.GetProperty("prompt").GetString() };
        };

        var result = await _client.RequestAsync("session/prompt", new { prompt = "привет" }).WaitAsync(wait);

        Assert.Equal("привет", result.GetProperty("echo").GetString());
        Assert.Equal("session/update:первая\nвторая", await update.Task.WaitAsync(wait));
    }
}

public sealed class RpcConnectionTests : IDisposable
{
    private readonly RpcConnection _ide;
    private readonly RpcConnection _extension;

    public RpcConnectionTests()
    {
        // Two one-way pipes make a duplex link between two connections in this process.
        var toExtension = new AnonymousPipeServerStream(PipeDirection.Out);
        var extensionIn = new AnonymousPipeClientStream(PipeDirection.In, toExtension.ClientSafePipeHandle);
        var toIde = new AnonymousPipeServerStream(PipeDirection.Out);
        var ideIn = new AnonymousPipeClientStream(PipeDirection.In, toIde.ClientSafePipeHandle);
        _ide = new RpcConnection(ideIn, toExtension);
        _extension = new RpcConnection(extensionIn, toIde);
    }

    public void Dispose()
    {
        _ide.Dispose();
        _extension.Dispose();
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30); // a ceiling, not a delay (slow CI machines)

    [Fact]
    public async Task Requests_go_both_ways_with_results_and_null()
    {
        _extension.RequestHandler = (method, p) => method switch
        {
            "add" => p.GetProperty("a").GetInt32() + p.GetProperty("b").GetInt32(),
            _ => null,
        };
        _ide.RequestHandler = (method, _) => method == "editor/activeFile" ? new { path = @"C:\p\a.cs" } : null;

        var sum = await _ide.RequestAsync("add", new { a = 2, b = 3 }).WaitAsync(Wait);
        var nothing = await _ide.RequestAsync("other", null).WaitAsync(Wait);
        var file = await _extension.RequestAsync("editor/activeFile", null).WaitAsync(Wait);

        Assert.Equal(5, sum.GetInt32());
        Assert.Equal(JsonValueKind.Null, nothing.ValueKind);
        Assert.Equal(@"C:\p\a.cs", file.GetProperty("path").GetString());
    }

    [Fact]
    public async Task An_RpcException_in_the_handler_is_an_error_response()
    {
        _extension.RequestHandler = (_, _) => throw new RpcException(RpcException.MethodNotFound, "нет такого метода");

        var error = await Assert.ThrowsAsync<RpcException>(() => _ide.RequestAsync("nope", null).WaitAsync(Wait));

        Assert.Equal(RpcException.MethodNotFound, error.Code);
        Assert.Equal("нет такого метода", error.Message);
    }

    [Fact]
    public async Task A_late_answer_from_a_task_and_a_late_error()
    {
        _extension.RequestHandler = (method, _) => method == "slow"
            ? Task.Run<object?>(async () => { await Task.Delay(50); return "готово"; })
            : Task.FromException<object?>(new RpcException(RpcException.InvalidParams, "плохо"));

        Assert.Equal("готово", (await _ide.RequestAsync("slow", null).WaitAsync(Wait)).GetString());
        var error = await Assert.ThrowsAsync<RpcException>(() => _ide.RequestAsync("bad", null).WaitAsync(Wait));
        Assert.Equal(RpcException.InvalidParams, error.Code);
    }

    [Fact]
    public async Task Notifications_arrive_in_the_order_they_were_sent()
    {
        var received = new List<int>();
        var all = new TaskCompletionSource();
        _extension.NotificationReceived += (method, p) =>
        {
            lock (received)
            {
                received.Add(p.GetProperty("n").GetInt32());
                if (received.Count == 100)
                {
                    all.SetResult();
                }
            }
        };

        for (var i = 0; i < 100; i++)
        {
            _ide.Notify("file/saved", new { n = i });
        }

        await all.Task.WaitAsync(Wait);
        Assert.Equal(Enumerable.Range(0, 100), received);
    }

    [Fact]
    public async Task When_the_other_side_goes_away_pending_and_new_requests_fail()
    {
        _extension.RequestHandler = (_, _) => new TaskCompletionSource<object?>().Task; // never answers
        var exited = new TaskCompletionSource();
        _ide.Exited += () => exited.TrySetResult();
        _ide.StoppedMessage = "расширение остановлено";

        var pending = _ide.RequestAsync("hang", null);
        await Task.Delay(50);
        _extension.Dispose();

        await exited.Task.WaitAsync(Wait);
        var error = await Assert.ThrowsAsync<RpcException>(() => pending.WaitAsync(Wait));
        Assert.Equal(RpcException.Stopped, error.Code);
        Assert.Equal("расширение остановлено", error.Message);
        Assert.True(_ide.HasExited);
        await Assert.ThrowsAsync<RpcException>(() => _ide.RequestAsync("again", null).WaitAsync(Wait));
    }
}
