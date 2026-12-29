using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Atoll.App.Terminals;
using Atoll.Core.Commands;
using Atoll.Core.Terminal;

namespace Atoll.App.Tests;

/// <summary>The Git panel without a mouse, the terminal for a screen reader.</summary>
[Collection(WindowTests.Name)]
public class KeyboardTests(WindowFixture fixture)
{
    [Fact]
    public async Task Files_are_staged_and_opened_from_the_keyboard()
    {
        var before = fixture.On(w => w.OpenPathsForTests.First(p => p.EndsWith("notes.txt", StringComparison.Ordinal)));
        var folder = Directory.CreateTempSubdirectory("atoll-git-keys-").FullName;
        try
        {
            Git(folder, "init -q -b main");
            foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
            {
                File.WriteAllText(Path.Combine(folder, name), "one\n");
            }

            Git(folder, "add -A");
            Git(folder, "-c user.name=t -c user.email=t@t commit -q -m first");
            Git(folder, "branch other");
            foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
            {
                File.WriteAllText(Path.Combine(folder, name), "two\n");
            }

            await fixture.OnAsync(w => w.OpenForTestsAsync(folder, Path.Combine(folder, "a.txt")));
            Assert.True(fixture.On(w => w.RunCommandForTests("trust.folder")));
            Assert.True(fixture.On(w => w.RunCommandForTests("plugin:git.showChanges")));
            ListBox List(MainWindow w, string name) => w.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == name);
            string? Chosen(MainWindow w) => (List(w, "GitChanges").SelectedItem as object)?.GetType().GetProperty("Spoken")!.GetValue(List(w, "GitChanges").SelectedItem) as string;
            await Until(w => w.GetVisualDescendants().OfType<ListBox>().Any(l => l.Name == "GitChanges" && l.ItemCount == 4));

            fixture.On(w => w.FocusPartForTests(WindowPart.Editor));
            fixture.On(w => w.RunCommandForTests("plugin:git.showChanges"));
            await Until(w => List(w, "GitChanges").IsKeyboardFocusWithin); // asked for from the keyboard: goes there

            // The arrows pass the title of the group; a row says what it is.
            fixture.On(w => List(w, "GitChanges").Focus(NavigationMethod.Tab));
            fixture.On(w => { List(w, "GitChanges").ContainerFromIndex(1)!.Focus(NavigationMethod.Tab); List(w, "GitChanges").SelectedIndex = 1; return 0; });
            Assert.Equal("a.txt, Modified", fixture.On(w => ControlAutomationPeer.CreatePeerForElement(List(w, "GitChanges").ContainerFromIndex(1)!).GetName()));
            fixture.On(w => Press(w, Key.Up));
            Assert.Equal("a.txt, Modified", fixture.On(Chosen));

            // Space stages and goes on to the next file.
            fixture.On(w => Press(w, Key.Space));
            await Until(w => List(w, "GitChanges").ItemCount == 5);
            Assert.Equal("b.txt, Modified", fixture.On(Chosen));
            Assert.True(fixture.On(w => List(w, "GitChanges").IsKeyboardFocusWithin));
            Assert.Equal("a.txt", Git(folder, "diff --cached --name-only").Trim());
            fixture.On(w => Press(w, Key.Space));
            await Until(w => Chosen(w) == "c.txt, Modified");

            // Over the title to the staged ones and back.
            fixture.On(w => Press(w, Key.Up));
            Assert.Equal("b.txt, Modified, staged", fixture.On(Chosen));

            fixture.On(w => Press(w, Key.Enter));
            await Until(w => w.OpenTitlesForTests.Contains("b.txt (staged)"));

            // The menu key opens the menu of the commit.
            fixture.On(w => w.RunCommandForTests("plugin:git.history"));
            await Until(w => w.GetVisualDescendants().OfType<ListBox>().Any(l => l.Name == "HistoryList" && l.ItemCount == 1));
            fixture.On(w => { var list = List(w, "HistoryList"); list.SelectedIndex = 0; return list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab); });
            Assert.StartsWith("first, main, other, t, today", fixture.On(w => AutomationProperties.GetName(List(w, "HistoryList").ContainerFromIndex(0)!)));
            fixture.On(w => Press(w, Key.Apps));
            Assert.True(fixture.On(w => List(w, "HistoryList").GetVisualDescendants().OfType<Control>().Any(c => c.ContextMenu is { IsOpen: true })));
            fixture.On(w => { foreach (var c in List(w, "HistoryList").GetVisualDescendants().OfType<Control>()) c.ContextMenu?.Close(); return 0; });

            // Down from the search box goes to the branches, Enter switches.
            var panel = fixture.On(w => (Control)w.GetVisualDescendants().First(v => v.GetType().Name == "GitPanel"));
            fixture.On(w => w.RunCommandForTests("plugin:git.switchBranch"));
            var branches = fixture.On(_ => panel.FindControl<ListBox>("BranchList")!);
            await Until(_ => branches.ItemCount == 3);
            fixture.On(_ =>
            {
                var filter = panel.FindControl<TextBox>("BranchFilter")!;
                filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, Source = filter });
                return 0;
            });
            Assert.Equal(1, fixture.On(_ => branches.SelectedIndex));
            fixture.On(_ =>
            {
                branches.SelectedIndex = 2;
                var row = branches.ContainerFromIndex(2)!;
                row.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = row });
                return 0;
            });
            await Until(_ => Git(folder, "branch --show-current").Trim() == "other");
        }
        finally
        {
            fixture.On(w => w.RunCommandForTests("tabs.closeAll"));
            Assert.True(fixture.On(w => w.RunCommandForTests("view.files")));
            await fixture.OnAsync(w => w.OpenForTestsAsync(Path.GetDirectoryName(before)!, before));
            fixture.On(w => w.RunCommandForTests("view.files"));
            Assert.Equal(WindowPart.Left, fixture.On(w => w.FocusedPartForTests));
            Assert.NotNull(fixture.On(w => w.FocusedRowForTests));
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git writes its objects read-only
            }

            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_terminal_says_the_output_and_not_what_is_typed() => fixture.On(_ =>
    {
        var session = NewSession();
        var reader = session.Reader;
        session.Model.Feed("PS D:\\> ");
        Assert.Equal("", reader.Read(quiet: false)); // the line is not finished
        Assert.Equal("PS D:\\>", reader.Read(quiet: true));

        reader.Typed("d"u8);
        session.Model.Feed("dir");
        Assert.Equal("", reader.Read(quiet: true));
        reader.Typed("\r"u8);
        session.Model.Feed("\r\n\x1b[32mone\x1b[0m\r\n\r\ntwo\r\nPS D:\\> ");
        Assert.Equal("one\ntwo", reader.Read(quiet: false));
        Assert.Equal("PS D:\\>", reader.Read(quiet: true));
        Assert.Equal("", reader.Read(quiet: true));
        return 0;
    });

    [Fact]
    public void Long_output_is_cut_and_a_line_is_said_once() => fixture.On(_ =>
    {
        var session = NewSession();
        var reader = session.Reader;
        session.Model.Feed("Continue? ");
        Assert.Equal("Continue?", reader.Read(quiet: true));
        session.Model.Feed("[y/N]\r\n");
        Assert.Equal("[y/N]", reader.Read(quiet: false));

        session.Model.Feed(new string('x', 100) + "\r\n"); // wider than the 80 columns
        Assert.Equal(new string('x', 100), reader.Read(quiet: false));

        for (var i = 0; i < 6000; i++) // more than the scrollback keeps
        {
            session.Model.Feed($"line {i}\r\n");
        }

        var said = reader.Read(quiet: true).Split('\n');
        Assert.EndsWith("lines skipped", said[0]);
        Assert.Equal(31, said.Length);
        Assert.Equal("line 5999", said[^1]);

        session.Model.Feed("\x1b[2J\x1b[3J\x1b[Hafter clear\r\n");
        Assert.Contains("after clear", reader.Read(quiet: true));
        return 0;
    });

    [Fact]
    public void Text_for_a_reader_waits_for_a_reader() => fixture.On(_ =>
    {
        var spoken = new Atoll.App.UI.SpokenText();
        spoken.Say("nobody listens");
        Assert.False(spoken.IsHeard);

        var peer = ControlAutomationPeer.CreatePeerForElement(spoken);
        var said = new List<object?>();
        peer.PropertyChanged += (_, e) => said.Add(e.NewValue);
        spoken.Say("one");
        spoken.Say("one");
        Assert.Equal(new object?[] { "one", "one " }, said);
        Assert.Equal(AutomationLiveSetting.Polite, peer.GetLiveSetting());
        return 0;
    });

    private static TerminalSession NewSession() => new(new ShellProfile("test", "Test", "test.exe", [], ShellKind.Cmd), "Test");

    private async Task Until(Func<MainWindow, bool> done)
    {
        for (var i = 0; i < 100; i++)
        {
            if (fixture.On(done))
            {
                return;
            }

            await Task.Delay(50);
        }

        var seen = fixture.On(w => string.Join(" | ", w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }).Select(t => t.Text)));
        Assert.Fail("Did not happen in 5 seconds. The window: " + seen);
    }

    private static int Press(Window w, Key key)
    {
        w.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        w.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        WindowFixture.Settle();
        return 0;
    }

    private static string Git(string folder, string arguments)
    {
        using var git = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardOutput = true, CreateNoWindow = true })!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output;
    }
}
