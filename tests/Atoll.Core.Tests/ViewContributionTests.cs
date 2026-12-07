using System.IO;
using System.Text.Json;
using Atoll.Core.Languages;
using Xunit;

namespace Atoll.Core.Tests;

public class ViewContributionTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [Fact]
    public void SidePanelIcon_IsReadFromContributes()
    {
        var json = """{ "views": [ { "id": "todo.list", "title": "TODO", "icon": "M 4 6.5 L 20 6.5" } ] }""";
        var contributes = JsonSerializer.Deserialize<PluginContributions>(json, Options)!;
        Assert.Equal("M 4 6.5 L 20 6.5", contributes.Views[0].Icon);
    }

    [Fact]
    public void TodoExample_HasAnIcon()
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Atoll.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "plugins", "Todo", "plugin.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var contributes = doc.RootElement.GetProperty("contributes").Deserialize<PluginContributions>(Options)!;
        Assert.False(string.IsNullOrWhiteSpace(contributes.Views[0].Icon));
    }
}
