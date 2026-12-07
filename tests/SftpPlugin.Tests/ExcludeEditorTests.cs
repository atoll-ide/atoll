using SftpPlugin.Core;

namespace SftpPlugin.Tests;

public sealed class ExcludeEditorTests
{
    [Fact]
    public void Unticking_a_folder_adds_an_anchored_rule_and_ticking_removes_it()
    {
        var rules = ExcludeEditor.Set([".git/"], "wp-content/uploads", isDirectory: true, excluded: true);
        Assert.Equal([".git/", "/wp-content/uploads/"], rules);
        Assert.True(ExcludeEditor.IsExcluded(rules, "wp-content/uploads", true));
        Assert.False(ExcludeEditor.IsExcluded(rules, "other/wp-content/uploads", true));

        rules = ExcludeEditor.Set(rules, "wp-content/uploads", isDirectory: true, excluded: false);
        Assert.Equal([".git/"], rules);
    }

    [Fact]
    public void Ticking_an_item_a_pattern_excludes_adds_an_exception()
    {
        var rules = ExcludeEditor.Set(["*.log"], "keep.log", isDirectory: false, excluded: false);
        Assert.Equal(["*.log", "!/keep.log"], rules);
        Assert.False(ExcludeEditor.IsExcluded(rules, "keep.log", false));
        Assert.True(ExcludeEditor.IsExcluded(rules, "other.log", false));

        rules = ExcludeEditor.Set(rules, "keep.log", isDirectory: false, excluded: true);
        Assert.Equal(["*.log"], rules);
    }

    [Fact]
    public void Nothing_is_added_when_the_state_is_already_right()
    {
        Assert.Equal(["node_modules/"], ExcludeEditor.Set(["node_modules/"], "node_modules", true, excluded: true));
        Assert.Empty(ExcludeEditor.Set([], "index.php", false, excluded: false));
    }

    [Fact]
    public void Items_inside_an_excluded_folder_cannot_be_ticked_alone()
    {
        string[] rules = ["/wp-content/cache/"];
        Assert.True(ExcludeEditor.ParentExcluded(rules, "wp-content/cache/page/index.html"));
        Assert.False(ExcludeEditor.ParentExcluded(rules, "wp-content/themes/style.css"));
        Assert.False(ExcludeEditor.ParentExcluded(rules, "wp-content/cache"));
    }

    [Fact]
    public void Remote_paths()
    {
        Assert.Equal("wp-content/uploads", RemoteBrowsing.Relative("/var/www/site", "/var/www/site/wp-content/uploads"));
        Assert.Equal("", RemoteBrowsing.Relative("/var/www/site/", "/var/www/site"));
        Assert.Null(RemoteBrowsing.Relative("/var/www/site", "/var/www/site2"));
        Assert.Equal("home", RemoteBrowsing.Relative("/", "/home"));
        Assert.Equal("/var", RemoteBrowsing.Parent("/var/www"));
        Assert.Equal("/", RemoteBrowsing.Parent("/var"));
        Assert.Null(RemoteBrowsing.Parent("/"));
        Assert.Equal(["b", "a.txt", "B.txt"], RemoteBrowsing.Sorted([new("a.txt", false, 1), new("B.txt", false, 1), new("b", true, 0)]).Select(e => e.Name));
    }
}
