using System.Text.Json.Nodes;
using Atoll.Core.Languages;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Settings other plugins lay over a language server's own (the WordPress stubs for Intelephense).</summary>
public sealed class ServerSettingsExtrasTests
{
    [Fact]
    public void Arrays_are_joined_objects_merged_values_replaced()
    {
        var own = JsonNode.Parse("""{"intelephense":{"stubs":["Core","standard"],"telemetry":{"enabled":false},"files":{"maxSize":5000000}}}""")!.AsObject();
        var extra = JsonNode.Parse("""{"intelephense":{"stubs":["wordpress","Core"],"files":{"maxSize":1}}}""")!.AsObject();

        var merged = ServerSettingsExtras.Merge(own, [extra])!;

        Assert.Equal("""["Core","standard","wordpress"]""", merged["intelephense"]!["stubs"]!.ToJsonString());
        Assert.False(merged["intelephense"]!["telemetry"]!["enabled"]!.GetValue<bool>());
        Assert.Equal(1, merged["intelephense"]!["files"]!["maxSize"]!.GetValue<int>());
        Assert.Equal(2, own["intelephense"]!["stubs"]!.AsArray().Count); // the input is not changed
    }

    [Fact]
    public void Added_settings_reach_the_server_section_and_go_away_when_disposed()
    {
        var definition = new ServerDefinition
        {
            Id = "php",
            Settings = JsonNode.Parse("""{"intelephense":{"stubs":["Core"]}}""")!.AsObject(),
        };
        var extras = new ServerSettingsExtras();
        string? changed = null;
        extras.Changed += id => changed = id;

        var handle = extras.Add("php", JsonNode.Parse("""{"intelephense":{"stubs":["wordpress"]}}""")!.AsObject());
        Assert.Equal("php", changed);
        Assert.Empty(extras.For("lang-other"));
        Assert.Equal("""["Core","wordpress"]""", definition.SettingsFor("intelephense.stubs", "", "", extras.For("php"))!.ToJsonString());

        changed = null;
        handle.Dispose();
        handle.Dispose();
        Assert.Equal("php", changed);
        Assert.Equal("""["Core"]""", definition.SettingsFor("intelephense.stubs", "", "", extras.For("php"))!.ToJsonString());
    }

    [Fact]
    public void A_server_without_settings_gets_the_extras_alone()
    {
        var extra = JsonNode.Parse("""{"a":{"b":[1]}}""")!.AsObject();
        Assert.Equal("""{"a":{"b":[1]}}""", ServerSettingsExtras.Merge(null, [extra])!.ToJsonString());
        Assert.Null(ServerSettingsExtras.Merge(null, []));
    }
}
