using System.Text;

namespace Atoll.App.Tests;

/// <summary>
/// The table of shortcuts in the guide is made from the commands themselves. After a new or changed command:
/// set UPDATE_GUIDE=1, run this test, and commit docs/guide/keys.md.
/// </summary>
[Collection(WindowTests.Name)]
public class GuideTests(WindowFixture fixture)
{
    private const string Start = "<!-- Made from the commands by GuideTests: do not edit by hand -->";
    private const string End = "<!-- End of the made part -->";

    private static readonly (string Title, string[] Prefixes)[] Groups =
    [
        ("Files and tabs", ["file.", "tabs."]),
        ("Find and go to", ["palette.", "find.", "search.", "nav."]),
        ("Editing", ["editor."]),
        ("Run and debug", ["run.", "debug."]),
        ("Panels and windows", ["view.", "window.", "settings.", "plugin:git."]),
        ("Terminal", ["terminal."]),
        ("In the file tree", ["tree."]),
    ];

    [Fact]
    public void The_shortcuts_in_the_guide_are_those_of_the_commands()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Atoll.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var file = Path.Combine(root, "docs", "guide", "keys.md");
        var page = File.ReadAllText(file).ReplaceLineEndings("\n");
        var from = page.IndexOf(Start, StringComparison.Ordinal) + Start.Length;
        var to = page.IndexOf(End, StringComparison.Ordinal);
        Assert.True(to > from, "keys.md has lost its marks");

        var made = fixture.On(w => Tables(w.CommandsForTests.ToList()));
        if (Environment.GetEnvironmentVariable("UPDATE_GUIDE") == "1")
        {
            File.WriteAllText(file, page[..from] + made + page[to..]);
            return;
        }

        Assert.Equal(made, page[from..to]);
    }

    private static string Tables(List<(string Id, string Title, IReadOnlyList<string> Defaults)> commands)
    {
        var withKeys = commands.Where(c => c.Defaults.Count > 0).ToList();
        var text = new StringBuilder("\n");
        foreach (var (title, prefixes) in Groups)
        {
            text.Append($"\n## {title}\n\n| | |\n|---|---|\n");
            foreach (var command in withKeys.Where(c => prefixes.Any(p => c.Id.StartsWith(p, StringComparison.Ordinal))).OrderBy(c => Array.FindIndex(prefixes, p => c.Id.StartsWith(p, StringComparison.Ordinal))).ToList())
            {
                text.Append($"| {string.Join(" or ", command.Defaults.Select(Code))} | {command.Title.TrimEnd('…')} |\n");
                withKeys.Remove(command);
            }
        }

        Assert.True(withKeys.Count == 0, "Commands without a group in GuideTests: " + string.Join(", ", withKeys.Select(c => c.Id)));
        return text.Append('\n').ToString();
    }

    private static string Code(string shortcut) => shortcut.Contains('`') ? $"`` {shortcut} ``" : $"`{shortcut}`";
}
