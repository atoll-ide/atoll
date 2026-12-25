using System.Text.Json;
using Atoll.Core.Plugins;
using Atoll.Sdk;

namespace Atoll.Languages.Tests;

/// <summary>Every plugin of the repository says in one line what it is and has an icon.</summary>
public sealed class PluginManifestTextTests
{
    [Fact]
    public void Every_plugin_has_a_short_summary_and_an_icon()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var files = Directory.GetDirectories(Path.Combine(LanguagePackTests.RepoRoot(), "plugins")).Select(d => Path.Combine(d, "plugin.json")).Where(File.Exists).ToList();
        Assert.True(files.Count > 20);
        foreach (var file in files)
        {
            var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(file), options)!;
            Assert.True(manifest.Summary.Length is > 0 and <= 60, $"{manifest.Id}: summary of 1 to 60 characters, now {manifest.Summary.Length}");
            Assert.True(PluginIcon.IsLetters(manifest.Icon) || PluginIcon.IsPath(manifest.Icon), $"{manifest.Id}: icon");
            Assert.All(manifest.Contributes?.Tools ?? [], t => Assert.False(string.IsNullOrWhiteSpace(t.Description), $"{manifest.Id}, {t.Id}: description"));
        }
    }

    /// <summary>The page about a plugin exists in every language of the IDE and says the same: as many sections, list items and links.</summary>
    [Fact]
    public void Every_plugin_has_a_readme_and_its_translations()
    {
        var plugins = Path.Combine(LanguagePackTests.RepoRoot(), "plugins");
        var packs = Directory.GetDirectories(plugins, "locale-*");
        Assert.NotEmpty(packs);
        var ids = new List<string>();
        foreach (var folder in Directory.GetDirectories(plugins).Where(d => File.Exists(Path.Combine(d, "plugin.json"))))
        {
            var id = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                .RootElement.GetProperty("id").GetString()!;
            ids.Add(id);
            var english = PluginReadme.Read(folder);
            Assert.True(english is not null, $"{id}: no README.md");
            Assert.DoesNotContain("](http://", english);
            foreach (var pack in packs)
            {
                var file = Path.Combine(pack, "readme", id + ".md");
                Assert.True(File.Exists(file), $"{id}: no {file}");
                Assert.True(Shape(english) == Shape(File.ReadAllText(file)), $"{id}: {file} differs from README.md: {Shape(english)} and {Shape(File.ReadAllText(file))}");
            }
        }

        foreach (var stale in packs.SelectMany(p => Directory.GetFiles(Path.Combine(p, "readme"))).Where(f => !ids.Contains(Path.GetFileNameWithoutExtension(f))))
        {
            Assert.Fail($"{stale}: there is no such plugin");
        }
    }

    private static string Shape(string markdown)
    {
        var lines = markdown.Split('\n');
        return $"{lines.Count(l => l.StartsWith("## "))} sections, {lines.Count(l => l.StartsWith("- "))} items, {lines.Count(l => l.Length > 2 && char.IsAsciiDigit(l[0]) && l[1] == '.')} steps, "
               + $"{markdown.Split("](https://").Length - 1} links";
    }
}
