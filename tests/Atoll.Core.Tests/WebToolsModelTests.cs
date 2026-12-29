using System.Text.Json.Nodes;
using Atoll.Core.Editing;
using Atoll.Core.Languages;

namespace Atoll.Core.Tests;

/// <summary>What a linter or formatter of the project needs from the server's description.</summary>
public sealed class WebToolsModelTests : IDisposable
{
    private readonly string _project = Directory.CreateTempSubdirectory("atoll-web-tools").FullName;

    public void Dispose() => Directory.Delete(_project, recursive: true);

    [Theory]
    [InlineData("""{ "devDependencies": { "prettier": "^3" } }""", true)]
    [InlineData("""{ "dependencies": { "prettier": "^3" } }""", true)]
    [InlineData("""{ "prettier": { "semi": false } }""", true)]
    [InlineData("""{ "name": "prettier", "devDependencies": { "prettier-plugin-x": "1" } }""", false)]
    [InlineData("""{ "devDependencies": [ "prettier" ] }""", false)]
    [InlineData("""{ "devDependencies": { "prettier" """, false)] // being typed
    [InlineData("[]", false)]
    public void A_package_json_that_names_the_tool_starts_it(string json, bool applies)
    {
        var server = new ServerDefinition { WhenFiles = [".prettierrc"], WhenPackages = ["prettier"] };
        var file = Path.Combine(_project, "src", "a.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Assert.False(server.AppliesTo(file, _project));

        File.WriteAllText(Path.Combine(_project, "package.json"), json);
        Assert.Equal(applies, server.AppliesTo(file, _project));
        Assert.False(server.AppliesTo(file, Path.Combine(_project, "src"))); // outside the opened folder

        Assert.True(server.IsConfigFile(Path.Combine(_project, "package.json")));
        Assert.False(new ServerDefinition { WhenFiles = [".prettierrc"] }.IsConfigFile("package.json"));
    }

    [Fact]
    public void Settings_name_the_projects_folder()
    {
        var root = Path.Combine(_project, "my site");
        var server = new ServerDefinition
        {
            Settings = new JsonObject { ["workspaceFolder"] = new JsonObject { ["uri"] = "${workspaceFolderUri}", ["name"] = "${workspaceFolderName}" } },
        };
        var folder = server.SettingsFor("", "", "", null, root + Path.DirectorySeparatorChar)!["workspaceFolder"]!;
        Assert.Equal("my site", (string?)folder["name"]);
        Assert.Equal(new Uri(root).AbsoluteUri, (string?)folder["uri"]);
        Assert.Contains("my%20site", (string?)folder["uri"]);
    }

    [Theory]
    [InlineData(true, "source.tsx", "meta.tag.tsx", "meta.jsx.children.tsx")]
    [InlineData(false, "source.tsx", "meta.tag.tsx", "meta.jsx.children.tsx", "meta.embedded.expression.tsx")]
    [InlineData(true, "source.tsx", "meta.jsx.children.tsx", "meta.embedded.expression.tsx", "meta.tag.tsx", "meta.jsx.children.tsx")]
    [InlineData(false, "source.tsx", "meta.jsx.children.tsx", "meta.tag.tsx")] // the attributes of an inner tag
    [InlineData(false, "source.tsx", "variable.other.tsx")]
    public void Markup_of_jsx_is_told_from_its_code(bool markup, params string[] scopes) =>
        Assert.Equal(markup, ScopeContext.FromScopes(scopes, "typescriptreact").InJsxMarkup);
}
