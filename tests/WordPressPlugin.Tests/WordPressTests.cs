using System.Text.Json;
using Atoll.Core.Languages;
using WordPressPlugin.Core;

namespace WordPressPlugin.Tests;

/// <summary>Finding a WordPress folder, PHP_CodeSniffer's setup and report, the hooks, WP-CLI's command line, the manifest.</summary>
public sealed class WordPressTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-wordpress-{Guid.NewGuid():N}");

    public WordPressTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_dir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Site(string relative = "site")
    {
        Write(Path.Combine(relative, "wp-load.php"), "<?php");
        Directory.CreateDirectory(Path.Combine(_dir, relative, "wp-includes"));
        return Path.Combine(_dir, relative);
    }

    [Fact]
    public void A_site_its_themes_and_plugins_are_found_and_ordinary_php_is_not()
    {
        var site = Site();
        var found = WordPressProject.Detect(site)!;
        Assert.Equal(WordPressKind.Site, found.Kind);
        Assert.Equal(site, found.SiteRoot);

        // A theme inside the site: the theme, with WP-CLI on the site.
        var theme = Path.GetDirectoryName(Write("site/wp-content/themes/mine/style.css", "/*\nTheme Name: My Theme\nVersion: 1.0\n*/"))!;
        var inside = WordPressProject.Detect(theme)!;
        Assert.Equal(WordPressKind.Theme, inside.Kind);
        Assert.Equal("My Theme", inside.Name);
        Assert.Equal(site, inside.SiteRoot);

        // A plugin on its own (a repository of one plugin): no site for WP-CLI.
        var plugin = Path.GetDirectoryName(Write("alone/my-plugin.php", "<?php\n/**\n * Plugin Name: Shop Helper\n * Version: 2\n */"))!;
        var single = WordPressProject.Detect(plugin)!;
        Assert.Equal((WordPressKind.Plugin, "Shop Helper", (string?)null), (single.Kind, single.Name, single.SiteRoot));

        // The site kept in "public" of a repository.
        Site("repo/public");
        Assert.Equal(Path.Combine(_dir, "repo", "public"), WordPressProject.Detect(Path.Combine(_dir, "repo"))!.SiteRoot);

        Directory.CreateDirectory(Path.Combine(_dir, "content", "wp-content", "plugins"));
        Assert.Equal(WordPressKind.Content, WordPressProject.Detect(Path.Combine(_dir, "content"))!.Kind);

        Write("laravel/index.php", "<?php echo 'hi';");
        Write("laravel/wp-load.php", "<?php // not WordPress: no wp-includes");
        Assert.Null(WordPressProject.Detect(Path.Combine(_dir, "laravel")));
        Assert.Null(WordPressProject.Detect(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void Header_fields_are_read_the_way_WordPress_reads_them()
    {
        var file = Write("h.php", "<?php\n/*\n * Plugin Name:   Spaced Name   \n * Description: x */");
        Assert.Equal("Spaced Name", WordPressProject.HeaderField(file, "Plugin Name"));
        Assert.Equal("x", WordPressProject.HeaderField(file, "Description"));
        Assert.Null(WordPressProject.HeaderField(file, "Theme Name"));
    }

    [Fact]
    public void The_report_of_PHP_CodeSniffer_is_read()
    {
        const string json = """
            Deprecated: something in PHP itself
            {"totals":{"errors":1,"warnings":1,"fixable":1},"files":{"D:\\site\\a.php":{"errors":1,"warnings":1,"messages":[
              {"message":"All output should be run through an escaping function.","source":"WordPress.Security.EscapeOutput.OutputNotEscaped","severity":5,"fixable":false,"type":"ERROR","line":3,"column":7},
              {"message":"Space after opening parenthesis required","source":"PEAR.Functions.FunctionCallSignature.SpaceAfterOpenBracket","severity":5,"fixable":true,"type":"WARNING","line":5,"column":2}]}}}
            """;
        var messages = PhpcsReport.Parse(json)!;

        Assert.Equal(2, messages.Count);
        Assert.Equal(new PhpcsMessage(3, 7, true, "All output should be run through an escaping function.", "WordPress.Security.EscapeOutput.OutputNotEscaped", false), messages[0]);
        Assert.False(messages[1].IsError);
        Assert.True(messages[1].Fixable);
        Assert.Null(PhpcsReport.Parse("PHP Fatal error: Uncaught Error"));
        Assert.Null(PhpcsReport.Parse("""{"totals":{} broken"""));
    }

    [Fact]
    public void Columns_with_tabs_are_turned_into_characters()
    {
        // WordPress counts a tab up to the next multiple of 4: "\t\techo" — echo is at column 9.
        Assert.Equal(2, PhpcsReport.CharacterOf("\t\techo $x;", 9, 4));
        Assert.Equal(2, PhpcsReport.CharacterOf("a\tb", 5, 4)); // "a" is column 1, the tab fills 2–4, "b" is column 5
        Assert.Equal(4, PhpcsReport.CharacterOf("    echo", 5, 4));
        Assert.Equal(2, PhpcsReport.CharacterOf("\t\techo", 3, 0)); // a tab as one
        Assert.Equal(3, PhpcsReport.CharacterOf("abc", 99, 4));

        Assert.Equal(4, PhpcsReport.LengthAt("echo $x;", 0));
        Assert.Equal(2, PhpcsReport.LengthAt("echo $x;", 5));
        Assert.Equal(1, PhpcsReport.LengthAt("a ( b", 2));
        Assert.Equal(0, PhpcsReport.LengthAt("abc", 3));
    }

    [Fact]
    public void The_projects_own_PHP_CodeSniffer_and_ruleset_come_first()
    {
        var root = Path.Combine(_dir, "proj");
        var file = Write("proj/wp-content/themes/t/functions.php", "<?php");
        var ide = Path.GetDirectoryName(Path.GetDirectoryName(Write("ide/bin/phpcs", "")))!;
        Write("ide/bin/phpcbf", "");

        var plain = PhpcsSetup.Find(file, root, ide)!;
        Assert.Equal(("WordPress", 4, false, (string?)null), (plain.Standard, plain.TabWidth, plain.ProjectCopy, plain.Ruleset));
        Assert.Equal(Path.Combine(ide, "bin", "phpcs"), plain.Phpcs);
        Assert.Equal([plain.Phpcs, "--report=json", "-q", "--no-colors", "--standard=WordPress", "--stdin-path=" + file, "-"], plain.CheckArguments(file));
        Assert.Null(PhpcsSetup.Find(file, root, null));

        var ruleset = Write("proj/phpcs.xml.dist", """<ruleset><rule ref="WordPress-Extra"/><arg name="tab-width" value="2"/></ruleset>""");
        Write("proj/vendor/squizlabs/php_codesniffer/bin/phpcs", "");
        var project = PhpcsSetup.Find(file, root, ide)!;
        Assert.True(project.ProjectCopy);
        Assert.Equal(ruleset, project.Standard);
        Assert.Equal(2, project.TabWidth);
        Assert.Equal(Path.Combine(root, "vendor", "squizlabs", "php_codesniffer", "bin", "phpcbf"), project.Phpcbf);

        // A ruleset nearer the file wins; one above the open folder is not looked at.
        var near = Write("proj/wp-content/themes/t/.phpcs.xml", "<ruleset><rule ref=\"PSR12\"/></ruleset>");
        Assert.Equal(near, PhpcsSetup.Find(file, root, ide)!.Standard);
        Assert.Equal(0, PhpcsSetup.Find(file, root, ide)!.TabWidth);
        Write("phpcs.xml", "<ruleset/>");
        File.Delete(near);
        File.Delete(ruleset);
        Assert.Equal("WordPress", PhpcsSetup.Find(file, root, ide)!.Standard);
    }

    [Fact]
    public void Hooks_are_found_with_their_place_and_kind()
    {
        const string code = "<?php\nadd_action( 'init', 'f' );\n\tdo_action(\"save_post_{$type}\", $id);\n$x = apply_filters( 'the_title', $t );\nremove_filter('the_title', 'g');\n// add_action( $dynamic, 'h' );\nmy_add_action( 'not_a_hook' );\n";
        var places = HookScanner.InText(code, "f.php").ToList();

        Assert.Equal(["init", "save_post_{$type}", "the_title", "the_title"], places.Select(p => p.Hook));
        Assert.Equal(new HookPlace("init", "add_action", HookUse.Adds, "f.php", 1, 0), places[0]);
        Assert.Equal((HookUse.Fires, 2, 1), (places[1].Use, places[1].Line, places[1].Column));
        Assert.Equal(HookUse.Fires, places[2].Use);
        Assert.Equal(HookUse.Other, places[3].Use);
    }

    [Fact]
    public void Dependencies_and_uploads_are_not_read()
    {
        Write("w/theme/functions.php", "<?php add_action('init','a');");
        Write("w/vendor/lib/x.php", "<?php add_action('vendor_hook','a');");
        Write("w/wp-content/uploads/evil.php", "<?php add_action('upload_hook','a');");
        Write("w/node_modules/y.php", "<?php add_action('node_hook','a');");
        Write("w/readme.txt", "add_action('txt','a')");

        var hooks = HookScanner.Scan(Path.Combine(_dir, "w"), CancellationToken.None).Select(p => p.Hook).ToList();
        Assert.Equal(["init"], hooks);
    }

    [Fact]
    public void A_typed_WP_CLI_command_is_split_like_a_shell_does()
    {
        Assert.Equal(["option", "update", "blogname", "My Site", ""], WpCli.SplitArguments("option update blogname \"My Site\" ''"));
        Assert.Equal(["user", "list", "--role=administrator"], WpCli.SplitArguments("  user   list --role=administrator "));
        Assert.Contains(WpCli.Commands, c => c.Arguments.SequenceEqual(["plugin", "update", "--all"]) && c.Confirm);
        Assert.DoesNotContain(WpCli.Commands, c => c.Arguments.SequenceEqual(["cache", "flush"]) && c.Confirm);
    }

    [Fact]
    public void The_manifest_tools_are_valid_and_the_snippets_parse()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "plugins", "WordPress");
        var manifest = JsonSerializer.Deserialize<Atoll.Sdk.PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(Atoll.Sdk.IdeApi.Version, manifest.ApiVersion);

        var tools = manifest.Contributes!.Tools.ToDictionary(t => t.Id);
        Assert.All(tools.Values, t => Assert.True(t.IsValid, t.Id));
        Assert.Equal(3, tools["phpcs-wordpress"].Parts.Count);
        Assert.Contains("php", tools["wp-cli"].Requires);

        using var snippets = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "snippets", "wordpress.json")));
        foreach (var snippet in snippets.RootElement.EnumerateObject())
        {
            var body = string.Join("\n", snippet.Value.GetProperty("body").EnumerateArray().Select(l => l.GetString()));
            var parsed = Atoll.Core.Editing.SnippetParser.Parse(body);
            Assert.False(string.IsNullOrEmpty(parsed.Text), snippet.Name);
            Assert.StartsWith("wp-", snippet.Value.GetProperty("prefix").GetString());
        }
    }
}
