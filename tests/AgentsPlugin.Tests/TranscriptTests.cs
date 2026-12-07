using AgentsPlugin.Acp;

namespace AgentsPlugin.Tests;

public class TranscriptTests
{
    private static Transcript New() => new(new SessionState("s1",
        [new SessionMode("read-only", "Read-only", null), new SessionMode("agent", "Auto", null)], "agent", []));

    private static ToolCallUpdate Call(string id, bool isNew = false, string? title = null, ToolCallStatus? status = null,
        string? output = null, string? delta = null, IReadOnlyList<FileDiff>? diffs = null) =>
        new(id, isNew, title, null, status, null, output, delta, diffs, null);

    [Fact]
    public void Chunks_join_into_one_message_until_the_role_or_the_message_changes()
    {
        var t = New();
        t.AddUserMessage("вопрос");
        t.Apply(new MessageChunk(MessageRole.Thought, "думаю", "r1"));
        t.Apply(new MessageChunk(MessageRole.Thought, "…", "r1"));
        t.Apply(new MessageChunk(MessageRole.Thought, "дальше", "r2"));
        t.Apply(new MessageChunk(MessageRole.Agent, "Ответ ", null));
        t.Apply(new MessageChunk(MessageRole.Agent, "готов", null));

        Assert.Equal(["вопрос", "думаю…", "дальше", "Ответ готов"], t.Items.Cast<TextItem>().Select(i => i.Text));
        Assert.Equal([MessageRole.User, MessageRole.Thought, MessageRole.Thought, MessageRole.Agent], t.Items.Cast<TextItem>().Select(i => i.Role));
    }

    [Fact]
    public void A_tool_call_keeps_its_place_and_changes_in_it()
    {
        var t = New();
        var added = 0;
        var changed = 0;
        t.ItemAdded += _ => added++;
        t.ItemChanged += _ => changed++;

        t.Apply(Call("t1", isNew: true, title: "Read a.cs", status: ToolCallStatus.InProgress));
        t.Apply(new MessageChunk(MessageRole.Agent, "между", null));
        t.Apply(Call("t1", output: "full text"));
        t.Apply(Call("t1", delta: " +more", status: ToolCallStatus.Failed));
        t.Apply(Call("t1", output: "replaced", diffs: [new FileDiff(@"C:\a.cs", "a", "b")]));
        t.Apply(Call("t2", status: ToolCallStatus.Completed)); // never announced

        Assert.Equal(3, t.Items.Count);
        var call = (ToolCallItem)t.Items[0];
        Assert.Equal("Read a.cs", call.Title);
        Assert.Equal(ToolCallStatus.Failed, call.Status);
        Assert.Equal("replaced", call.Output);
        Assert.Equal(@"C:\a.cs", Assert.Single(call.Diffs).Path);
        Assert.Equal(ToolCallStatus.Completed, ((ToolCallItem)t.Items[2]).Status);
        Assert.Equal(3, added);
        Assert.Equal(3, changed);
    }

    [Fact]
    public void Long_output_keeps_its_end()
    {
        var t = New();
        t.Apply(Call("t1", isNew: true));
        for (var i = 0; i < 100; i++)
        {
            t.Apply(Call("t1", delta: new string((char)('a' + i % 26), 1024)));
        }

        var call = (ToolCallItem)t.Items[0];
        Assert.Equal(ToolCallItem.MaxOutputLength, call.Output.Length);
        Assert.True(call.OutputTruncated);
        Assert.EndsWith(new string((char)('a' + 99 % 26), 1024), call.Output);
    }

    [Fact]
    public void Session_state_follows_the_updates()
    {
        var t = New();
        var changes = 0;
        t.StateChanged += () => changes++;

        t.Apply(new ModeUpdate("read-only"));
        t.Apply(new PlanUpdate([new PlanEntry("шаг 1", "completed", "high"), new PlanEntry("шаг 2", "pending", null)]));
        t.Apply(new TitleUpdate("Правка README"));
        t.Apply(new UsageUpdate(10, 100));
        t.Apply(new ConfigOptionsUpdate([new ConfigOption("model", "Model", null, "model", "b", [])]));
        t.Apply(new CommandsUpdate([new AgentCommand("plan", "Plan mode", null)]));

        Assert.Equal("read-only", t.CurrentModeId);
        Assert.Equal(2, t.Plan.Count);
        Assert.Equal("Правка README", t.Title);
        Assert.Equal(100, t.Usage!.Size);
        Assert.Equal("b", t.ConfigOptions[0].CurrentValue);
        Assert.Equal("plan", t.Commands[0].Name);
        Assert.Equal(6, changes);
        Assert.Empty(t.Items);
    }
}
