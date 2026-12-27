using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Commands;
using Xunit;

namespace Atoll.Core.Tests;

public class KeymapTests
{
    [Theory]
    [InlineData("shift+ctrl+t", "Ctrl+Shift+T")]
    [InlineData("Ctrl+,", "Ctrl+,")]
    [InlineData("alt+shift+a", "Shift+Alt+A")]
    [InlineData("f12", "F12")]
    [InlineData("Control+Escape", "Ctrl+Esc")]
    [InlineData("Ctrl+Num+", "Ctrl+Num+")]
    [InlineData("ctrl+num0", "Ctrl+Num0")]
    [InlineData("Ctrl+`", "Ctrl+`")]
    [InlineData(" Ctrl + Shift + [ ", "Ctrl+Shift+[")]
    public void Normalize(string input, string expected) => Assert.Equal(expected, Keymap.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Hyper+A")]
    [InlineData("F25")]
    public void Normalize_RejectsNonShortcuts(string input) => Assert.Null(Keymap.Normalize(input));

    private static Keymap Sample(Dictionary<string, List<string>>? overrides = null) => new(new[]
    {
        new CommandInfo("file.save", "Сохранить", new[] { "Ctrl+S" }),
        new CommandInfo("tabs.reopen", "Открыть закрытую вкладку", new[] { "Ctrl+Shift+T" }),
        new CommandInfo("symbols.workspace", "Символы проекта", new[] { "Ctrl+T" }),
        new CommandInfo("zoom.in", "Крупнее", new[] { "Ctrl+=", "Ctrl+Num+" }),
    }, overrides);

    [Fact]
    public void A_key_shared_with_a_command_that_works_at_times_is_no_conflict_until_the_user_changes_it()
    {
        Keymap Map(Dictionary<string, List<string>>? own = null) => new(new[]
        {
            new CommandInfo("view.nextPart", "Next part", new[] { "F6" }),
            new CommandInfo("debug.pause", "Pause", new[] { "F6" }, Conditional: true),
        }, own);
        Assert.Equal(new[] { "debug.pause", "view.nextPart" }, Map().CommandsFor("F6"));
        Assert.Empty(Map().ConflictsOf("view.nextPart"));
        Assert.Empty(Map().CommandsFor("F7"));
        Assert.Single(Map(new() { ["view.nextPart"] = new() { "F6" } }).ConflictsOf("debug.pause"));
    }

    [Fact]
    public void Defaults_AreUsed()
    {
        var map = Sample();
        Assert.Equal("file.save", map.CommandFor("ctrl+s"));
        Assert.Equal("zoom.in", map.CommandFor("Ctrl+Num+"));
        Assert.Equal(new[] { "Ctrl+=", "Ctrl+Num+" }, map.GesturesOf("zoom.in"));
        Assert.False(map.IsCustom("file.save"));
    }

    [Fact]
    public void Override_ReplacesDefaults_EmptyRemoves()
    {
        var map = Sample(new() { ["file.save"] = new() { "ctrl+alt+s" }, ["zoom.in"] = new() });
        Assert.Null(map.CommandFor("Ctrl+S"));
        Assert.Equal("file.save", map.CommandFor("Ctrl+Alt+S"));
        Assert.Empty(map.GesturesOf("zoom.in"));
        Assert.True(map.IsCustom("zoom.in"));
    }

    [Fact]
    public void Conflict_FirstRegisteredWins_AndIsReported()
    {
        var map = Sample();
        map.Set("tabs.reopen", new[] { "Ctrl+T" });
        Assert.Equal("tabs.reopen", map.CommandFor("Ctrl+T")); // tabs.reopen is registered before symbols.workspace
        var conflict = Assert.Single(map.ConflictsOf("symbols.workspace"));
        Assert.Equal("Ctrl+T", conflict.Gesture);
        Assert.Equal(new[] { "tabs.reopen" }, conflict.Others);
    }

    [Fact]
    public void Reset_BringsBackDefaults()
    {
        var map = Sample(new() { ["file.save"] = new() { "F5" } });
        map.Set("file.save", null);
        Assert.Equal("file.save", map.CommandFor("Ctrl+S"));
        map.Set("file.save", new[] { "F5" });
        map.ResetAll();
        Assert.Empty(map.Overrides);
    }

    [Fact]
    public void File_RoundTrips_AndBrokenFileMeansDefaults()
    {
        var map = Sample();
        map.Set("file.save", new[] { "Ctrl+Alt+S", "nonsense" });
        var parsed = Keymap.ParseOverrides(map.SerializeOverrides());
        Assert.Equal(new[] { "Ctrl+Alt+S" }, parsed["file.save"]);

        Assert.Empty(Keymap.ParseOverrides("{ not json"));
        Assert.Empty(Keymap.ParseOverrides("[1,2]"));
        var single = Keymap.ParseOverrides("{ \"a\": \"Ctrl+K\", \"b\": 5, // comment\n }");
        Assert.Equal(new[] { "Ctrl+K" }, single["a"]);
        Assert.False(single.ContainsKey("b"));

        var path = Path.Combine(Path.GetTempPath(), $"atoll-keys-{System.Guid.NewGuid():N}", "keybindings.json");
        map.SaveOverrides(path);
        Assert.Equal(new[] { "Ctrl+Alt+S" }, Keymap.LoadOverrides(path)["file.save"]);
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }
}
