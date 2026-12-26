using System.Text.Json;
using System.Text.Json.Nodes;
using Atoll.Core.Files;
using Atoll.Core.Settings;
using Atoll.Core.Windows;

namespace Atoll.Core.Tests;

public sealed class SeveralWindowsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("atoll-windows-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static JsonNode J(string text) => JsonNode.Parse(text)!;

    // ---------- Merging ----------

    [Theory]
    [InlineData("""{"a":1,"b":1}""", """{"a":2,"b":1}""", """{"a":1,"b":3}""", """{"a":2,"b":3}""")]
    [InlineData("""{"a":1}""", """{"a":2}""", """{"a":3}""", """{"a":2}""")]
    [InlineData("""{"a":1}""", """{"a":1}""", """{"a":1,"future":true}""", """{"a":1,"future":true}""")]
    [InlineData("""{"a":1}""", """{"a":2}""", """{"a":1,"future":true}""", """{"a":2,"future":true}""")]
    [InlineData("""{"a":1,"b":1}""", """{"a":1}""", """{"a":2,"b":1}""", """{"a":2}""")]
    [InlineData("""{"a":1}""", """{"a":null}""", """{"a":1,"b":1}""", """{"a":null,"b":1}""")]
    [InlineData("""{"a":false,"b":1}""", """{"a":false,"b":2}""", """{"b":1}""", """{"b":2}""")]
    [InlineData("""["x","y"]""", """["y","mine"]""", """["x","y","theirs"]""", """["y","theirs","mine"]""")]
    [InlineData("""[{"Id":1,"n":1},{"Id":2,"n":1}]""", """[{"Id":1,"n":2},{"Id":2,"n":1}]""", """[{"Id":1,"n":1},{"Id":2,"n":5},{"Id":3}]""",
        """[{"Id":1,"n":2},{"Id":2,"n":5},{"Id":3}]""")]
    [InlineData("""{"e":{"x":1,"y":1}}""", """{"e":{"x":2,"y":1}}""", """{"e":{"x":1,"y":2}}""", """{"e":{"x":2,"y":2}}""")]
    public void Merge_puts_only_own_changes_into_the_file(string known, string mine, string disk, string expected) =>
        Assert.True(JsonNode.DeepEquals(J(expected), SharedJson.Merge(J(known), J(mine), J(disk))),
            SharedJson.Merge(J(known), J(mine), J(disk))?.ToJsonString());

    [Fact]
    public void Writers_at_the_same_time_lose_nothing()
    {
        var file = Path.Combine(_folder, "shared.json");
        const int writers = 6, each = 25;
        var threads = Enumerable.Range(0, writers).Select(w => new Thread(() =>
        {
            var shared = new SharedJson(file);
            var mine = new JsonObject { ["list"] = new JsonArray() };
            shared.Known = mine.DeepClone();
            for (var i = 0; i < each; i++)
            {
                mine[$"w{w}-{i}"] = i;
                mine["list"]!.AsArray().Add($"w{w}-{i}");
                shared.Save(mine);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        var result = new SharedJson(file).Read()!.AsObject();
        Assert.Equal(writers * each + 1, result.Count);
        Assert.Equal(writers * each, result["list"]!.AsArray().Count);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_overwritten()
    {
        var file = Path.Combine(_folder, "shared.json");
        File.WriteAllText(file, """{"theirs":1}""");
        var shared = new SharedJson(file) { Known = new JsonObject() };
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => shared.Save(J("""{"mine":1}""")));
        }

        var merged = shared.Save(J("""{"mine":1}"""));
        Assert.True(JsonNode.DeepEquals(J("""{"theirs":1,"mine":1}"""), merged));
    }

    [Fact]
    public void Every_window_gets_a_folder_of_its_own()
    {
        var folder = Path.Combine(_folder, "snapshots");
        var (first, held) = SharedLock.FreeFolder(folder);
        var (second, held2) = SharedLock.FreeFolder(folder);
        Assert.Equal((folder, folder + "-2"), (first, second));
        held!.Dispose();
        var (third, held3) = SharedLock.FreeFolder(folder);
        Assert.Equal(folder, third);
        held2!.Dispose();
        held3!.Dispose();
    }

    [Fact]
    public void Settings_of_two_windows_come_together()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{"LastFolder":"C:\\Old","TrustMigrated":true}"""); // of an older version: most keys are missing
        var (fileA, fileB) = (new SettingsFile(path), new SettingsFile(path));
        var a = fileA.Load();
        fileA.Save(a);
        var b = fileB.Load();
        var seen = new List<string>();
        fileB.ChangedElsewhere += names => seen.AddRange(names);
        var editorOfB = b.Editor;

        (a.LastFolder, a.LeftIslandCollapsed, a.FormatOnSave, a.Proxy) = (@"C:\A", true, !a.FormatOnSave, "http://p:1");
        a.Editor.FontSize = 21;
        a.Trust(@"C:\A");
        a.RememberFolder(@"C:\A");
        fileA.Save(a);
        b.LastFolder = @"C:\B";
        b.Editor.WordWrap = !b.Editor.WordWrap;
        b.RememberFolder(@"C:\B");
        fileB.Reload(b); // before saving: its own changes stay

        Assert.Equal((21d, a.FormatOnSave, "http://p:1", @"C:\B", false), (b.Editor.FontSize, b.FormatOnSave, b.Proxy, b.LastFolder, b.LeftIslandCollapsed));
        Assert.Same(editorOfB, b.Editor);
        Assert.NotEqual(a.Editor.WordWrap, b.Editor.WordWrap);
        Assert.True(b.IsTrusted(@"C:\A"));
        Assert.Contains(nameof(AppSettings.Editor), seen);
        Assert.DoesNotContain(nameof(AppSettings.LastFolder), seen);

        fileB.Save(b);
        fileA.Reload(a);
        Assert.Equal(b.Editor.WordWrap, a.Editor.WordWrap);
        Assert.Equal(@"C:\A", a.LastFolder);
        a.Proxy = null; // back to the default: gone for the others too
        a.FormatOnSave = !a.FormatOnSave;
        fileA.Save(a);
        fileB.Reload(b);
        Assert.Null(b.Proxy);
        Assert.Equal(a.FormatOnSave, b.FormatOnSave);

        fileB.Save(b);
        b.LeftIslandCollapsed = false;
        fileB.Save(b);
        var next = new SettingsFile(path).Load(); // the file is readable, with the window saved last
        Assert.False(next.IsFirstRun);
        Assert.Equal((21d, @"C:\B", false), (next.Editor.FontSize, next.LastFolder, next.LeftIslandCollapsed));
        Assert.Equal([@"C:\B", @"C:\A"], next.RecentFolders);
    }

    [Fact]
    public void Breakpoints_of_another_window_are_taken_over_without_a_change()
    {
        var store = new Atoll.Core.Debugging.BreakpointStore();
        store.Toggle(@"C:\a.cs", 3);
        store.Toggle(@"C:\b.cs", 5);
        var saved = store.Snapshot();
        saved.Remove(@"C:\b.cs");
        saved[@"C:\c.cs"] = [new() { Line = 7 }, new() { Line = 2 }];
        var states = new List<string>();
        store.Changed += _ => Assert.Fail("nothing to save");
        store.StatesChanged += states.Add;

        store.TakeOver(saved);
        Assert.Equal(2, states.Count);
        Assert.Equal([3], store.For(@"C:\a.cs").Select(b => b.Line));
        Assert.Empty(store.For(@"C:\b.cs"));
        Assert.Equal([2, 7], store.For(@"C:\c.cs").Select(b => b.Line));
    }

    // ---------- History ----------

    [Fact]
    public void Histories_of_two_windows_keep_the_versions_of_both()
    {
        var file = Path.Combine(_folder, "a.txt");
        var history = Path.Combine(_folder, "history");
        var (one, two) = (new FileHistory(history), new FileHistory(history));
        var time = DateTime.UtcNow.AddHours(-3);
        for (var i = 0; i < 6; i++)
        {
            var window = i % 2 == 0 ? one : two;
            var text = $"text {i}";
            window.Add(file, VersionKind.Saved, () => System.Text.Encoding.UTF8.GetBytes(text), time.AddMinutes(10 * i));
            Assert.True(window.Flush(TimeSpan.FromSeconds(10)));
        }

        foreach (var window in new[] { one, two, new FileHistory(history) })
        {
            var versions = window.Versions(file);
            Assert.Equal(6, versions.Count);
            Assert.All(versions, v => Assert.NotNull(window.Read(v)));
        }
    }

    // ---------- Projects ----------

    [Fact]
    public void A_project_keeps_its_files_and_look()
    {
        var sessions = new ProjectSessions(Path.Combine(_folder, "sessions"));
        var settings = new AppSettings { LastFolder = @"C:\One", OpenFiles = [@"C:\One\a.cs"], ActiveFile = @"C:\One\a.cs", TerminalHeight = 333 };
        sessions.Save(settings);

        Assert.False(sessions.Load(@"C:\Two", settings));
        Assert.Equal(@"C:\Two", settings.LastFolder);
        Assert.Empty(settings.OpenFiles);
        settings.TerminalHeight = 111;

        Assert.True(sessions.Load(@"c:\one\", settings, onlyFiles: true));
        Assert.Equal([@"C:\One\a.cs"], settings.OpenFiles);
        Assert.Equal(111, settings.TerminalHeight);
        sessions.Load(@"C:\One", settings);
        Assert.Equal(333, settings.TerminalHeight);
    }

    [Fact]
    public void Names_of_the_window_state_are_settings() =>
        Assert.All(ProjectSessions.Names, n => Assert.NotNull(typeof(AppSettings).GetProperty(n)));

    // ---------- Windows ----------

    [Fact]
    public void Windows_see_each_other_and_a_crash_is_noticed()
    {
        var (one, two) = (new OpenWindows(_folder), new OpenWindows(_folder));
        one.Register(@"C:\One");
        two.Register(null);
        two.Update(w => w with { Folder = @"C:\Two", ActivatedUtc = DateTime.UtcNow.AddMinutes(1) });
        Assert.Equal(@"C:\Two", Assert.Single(one.Others()).Folder);
        Assert.Empty(one.Crashed());

        two.Leave(reopen: true); // as Windows does at a shutdown
        Assert.Empty(one.Others());
        var crashed = Assert.Single(one.Crashed());
        Assert.Equal(@"C:\Two", crashed.Folder);
        one.Forget(crashed);
        one.Leave();
        Assert.Empty(Directory.GetFiles(_folder));

        one.Remember([@"C:\One", null]);
        Assert.Equal([@"C:\One", null], one.TakeRemembered());
        Assert.Empty(one.TakeRemembered());
    }

    private static WindowInfo W(string? folder, string? backups = null) => new(folder ?? "none", 1, folder, backups, default);

    private static StartPlan Decide(StartRequest request, WindowInfo[] open, WindowInfo[]? crashed = null, string?[]? remembered = null) =>
        StartPlan.Decide(request, open, crashed ?? [], remembered ?? [], _ => true);

    private static StartRequest Folders(params string[] folders) => new(folders, []);

    [Fact]
    public void First_start_opens_what_was_open()
    {
        var plain = Decide(Folders(), []);
        Assert.True(plain is { Opens: true, IsFirst: true, AsLastTime: true, Folder: null, Start.Count: 0 });

        var all = Decide(Folders(), [], [W(@"C:\C", "b1")], [@"C:\A", null, @"C:\B", @"c:\a"]);
        Assert.Equal(@"C:\A", all.Folder);
        Assert.Equal([new WindowToStart(@"C:\B"), new WindowToStart(@"C:\C", "b1")], all.Start);

        var asked = Decide(Folders(@"C:\X"), [], [W(@"C:\C", "b1")], [@"C:\A"]);
        Assert.Equal(@"C:\X", asked.Folder);
        Assert.Equal([new WindowToStart(@"C:\C", "b1")], asked.Start);

        var loose = Decide(Folders(), [], [], [null, @"C:\B"]);
        Assert.True(loose is { AsLastTime: true, Folder: null });
        Assert.Equal([new WindowToStart(@"C:\B")], loose.Start);

        var oneCrashed = Decide(Folders(), [W(@"C:\A")], [W(@"C:\B", "b2")]);
        Assert.True(oneCrashed is { Opens: true, IsFirst: false, Folder: @"C:\B", Backups: ["b2"], Settled.Count: 1 });

        var empty = Decide(new StartRequest([], [], NewWindow: true), []);
        Assert.True(empty is { Opens: true, Folder: null, AsLastTime: false });
    }

    [Fact]
    public void A_folder_goes_to_its_window_to_an_empty_one_or_to_a_new_one()
    {
        var there = Decide(Folders(@"c:\a\"), [W(@"C:\B"), W(@"C:\A")]);
        Assert.False(there.Opens);
        Assert.Equal((@"C:\A", 0), (there.Send.Single().Window.Folder, there.Send.Single().Paths.Count));

        var empty = Decide(Folders(@"C:\N"), [W(null), W(@"C:\A")]);
        Assert.False(empty.Opens);
        Assert.Equal([@"C:\N"], empty.Send.Single().Paths);

        var own = Decide(Folders(@"C:\N"), [W(@"C:\A")]);
        Assert.True(own is { Opens: true, IsFirst: false, Folder: @"C:\N", Send.Count: 0 });

        var forced = Decide(new StartRequest([@"C:\N"], [], NewWindow: true, Backups: "b"), [W(null)], [W(@"C:\N", "old"), W(@"C:\M")]);
        Assert.True(forced is { Opens: true, Folder: @"C:\N" });
        Assert.Equal(["old", "b"], forced.Backups);
        Assert.Single(forced.Settled);
    }

    [Fact]
    public void A_file_goes_to_the_window_of_its_project()
    {
        var open = new[] { W(@"C:\B"), W(@"C:\A"), W(@"C:\A\inner") };
        var plan = Decide(new StartRequest([], [@"C:\A\x.cs", @"C:\A\inner\y.cs", @"D:\z.cs"]), open);
        Assert.False(plan.Opens);
        Assert.Equal([@"C:\A", @"C:\A\inner", @"C:\B"], plan.Send.Select(s => s.Window.Folder!));

        var both = Decide(new StartRequest([@"C:\N"], [@"C:\N\new.cs"]), open);
        Assert.Equal([@"C:\N\new.cs"], both.Files);

        Assert.Equal(@"C:\B", Decide(Folders(), open).Send.Single().Window.Folder); // the shortcut again
        Assert.True(Decide(new StartRequest([], [], NewWindow: true), open) is { Opens: true, Send.Count: 0 });
    }
}
