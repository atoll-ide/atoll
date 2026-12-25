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
        }
    }
}
