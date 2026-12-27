using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

public class PluginManifestTests
{
    private static readonly ApiRange Api = new(3, 9);

    private static string Error(string json) => Assert.Throws<InvalidDataException>(() => PluginManifest.Read(json, Api)).Message;

    [Fact]
    public void Fields_and_contributions_of_a_later_version_are_passed_over()
    {
        var manifest = PluginManifest.Read("""
            // a comment
            { "id": "x", "apiVersion": 9, "tags": ["web"], "future": { "a": 1 },
              "contributes": { "languages": [ { "id": "x", "extensions": [".x"], "later": true } ], "databases": [ {} ] }, }
            """, Api);

        Assert.Equal("x", manifest.Name);
        Assert.Equal(".x", Assert.Single(manifest.Contributes!.Languages).Extensions[0]);
    }

    /// <summary>The user is told to update the IDE, not that the file is wrong.</summary>
    [Theory]
    [InlineData("""{ "id": "x", "apiVersion": 10, "contributes": { "databases": [ {} ] } }""")]
    [InlineData("""{ "id": "x", "apiVersion": 10, "contributes": [ "another shape" ] }""")]
    public void A_plugin_for_a_newer_ide_says_so_whatever_is_in_it(string json) => Assert.Contains("newer IDE", Error(json));

    [Fact]
    public void Only_code_inside_the_ide_can_be_too_old()
    {
        Assert.Contains("too old", Error("""{ "id": "x", "apiVersion": 2, "assembly": "X.dll", "entryType": "X" }"""));
        Assert.Contains("too old", Error("""{ "id": "x", "assembly": "X.dll", "entryType": "X" }"""));
        Assert.True(PluginManifest.Read("""{ "id": "x", "apiVersion": 2, "process": { "command": "x.exe" } }""", Api).IsProcess);
        Assert.False(PluginManifest.Read("""{ "id": "x", "contributes": { "languages": [ { "id": "x" } ] } }""", Api).HasCode);
        Assert.Equal(3, PluginManifest.Read("""{ "id": "x", "apiVersion": 3, "assembly": "X.dll", "entryType": "X" }""", Api).ApiVersion);
    }

    [Theory]
    [InlineData("[]", "empty")]
    [InlineData("""{ "contributes": {} }""", "no id")]
    [InlineData("""{ "id": "x" }""", "neither")]
    [InlineData("""{ "id": "x", "apiVersion": 0 }""", "apiVersion")]
    [InlineData("""{ "id": "x", "apiVersion": 5, "assembly": "X.dll" }""", "entryType")]
    public void What_is_wrong_is_said(string json, string word) => Assert.Contains(word, Error(json));
}
