using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Atoll.Core.Plugins;
using Atoll.Sdk;

namespace PluginApi.Tests;

/// <summary>
/// Keeps the promise of docs/plugin-api.md: what plugins use stays as it was. The files are written by
/// tools/PluginApi, see "When the tests fail" there.
/// </summary>
public class PluginApiTests
{
    /// <summary>Plugins get these from the IDE and never write their own, so they may get new members.</summary>
    private static readonly HashSet<string> ImplementedByIde =
    [
        typeof(IIdeHost).FullName!, typeof(IEditorService).FullName!, typeof(IEditorDocument).FullName!, typeof(IEditorPane).FullName!,
        typeof(ISidePanel).FullName!, typeof(ITerminalTab).FullName!,
    ];

    private static readonly ApiSurface Api = ApiSurface.Read(AppContext.BaseDirectory);

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    private static string ApiFolder => Path.Combine(Here(), "api");

    private static string Repository => Path.GetFullPath(Path.Combine(Here(), "..", ".."));

    [Fact]
    public void The_api_is_as_written_down()
    {
        var file = Path.Combine(ApiFolder, IdeApi.Version + ".txt");
        var written = File.Exists(file) ? ApiFiles.Read(file) : [];
        var now = Api.Lines();
        var changes = written.Except(now).Select(l => "- " + l).Concat(now.Except(written).Select(l => "+ " + l)).ToList();
        var advice = ApiFiles.ReleasedIn(ApiFolder).ContainsKey(IdeApi.Version)
            ? $"API {IdeApi.Version} is released: raise IdeApi.Version, then write the new file"
            : "If this is meant, write the file again";
        Assert.True(changes.Count == 0, $"{advice} (docs/plugin-api.md):\n" + string.Join("\n", changes.Take(40)));
    }

    [Fact]
    public void Released_versions_are_not_rewritten()
    {
        foreach (var (version, hash) in ApiFiles.ReleasedIn(ApiFolder))
        {
            Assert.True(hash == ApiFiles.HashOf(ApiFiles.Read(Path.Combine(ApiFolder, version + ".txt"))),
                $"api/{version}.txt was changed after API {version} was released");
        }
    }

    [Fact]
    public void Nothing_a_supported_version_promised_is_gone()
    {
        var now = Api.Lines();
        foreach (var file in Directory.EnumerateFiles(ApiFolder, "*.txt"))
        {
            if (int.TryParse(Path.GetFileNameWithoutExtension(file), out var version) && version >= IdeApi.Oldest && version < IdeApi.Version)
            {
                var breaks = ApiSurface.Breaks(ApiFiles.Read(file), now, ImplementedByIde);
                Assert.True(breaks.Count == 0, $"Plugins for API {version} would break:\n" + string.Join("\n", breaks));
            }
        }
    }

    public static TheoryData<string> Published() =>
        new(Directory.EnumerateFiles(Path.Combine(Here(), "published"), "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)!));

    /// <summary>The packages people have installed: everything they refer to is still there.</summary>
    [Theory]
    [MemberData(nameof(Published))]
    public void Published_plugins_still_fit(string package)
    {
        var lines = ApiFiles.Read(Path.Combine(Here(), "published", package + ".txt"));
        if (int.Parse(lines[0]["apiVersion ".Length..]) < IdeApi.Oldest)
        {
            return; // the IDE refuses it and says why
        }

        var missing = Api.Missing(lines.Skip(1).Select(ApiUse.Parse));
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    public static TheoryData<string> OwnPlugins()
    {
        var plugins = new TheoryData<string>();
        foreach (var manifest in Directory.EnumerateDirectories(Path.Combine(Repository, "plugins")).Select(d => Path.Combine(d, "plugin.json")).Where(File.Exists))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (json.RootElement.TryGetProperty("assembly", out var assembly))
            {
                plugins.Add(assembly.GetString()!);
            }
        }

        return plugins;
    }

    /// <summary>Our plugins are updated from the catalog like any other: they too use only what is promised.</summary>
    [Theory]
    [MemberData(nameof(OwnPlugins))]
    public void Own_plugins_use_only_the_api(string assembly)
    {
        var uses = PluginUses.OfAssembly(Path.Combine(AppContext.BaseDirectory, assembly));
        Assert.NotEmpty(uses);
        var others = Api.NotPromised(uses);
        Assert.True(others.Count == 0, "Not part of the plugin API (mark with [PluginApi] or do without):\n" + string.Join("\n", others));
    }

    /// <summary>As the IDE does it: the IDE's assemblies are shared, every other library is found in the plugin's folder.</summary>
    [Theory]
    [MemberData(nameof(OwnPlugins))]
    public void Own_plugins_load_with_their_libraries(string assembly)
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var name = Path.GetFileNameWithoutExtension(assembly);
        var folder = Path.Combine(Repository, "src", "Atoll.App", "bin", configuration, "net10.0", "plugins", name);
        var context = new PluginLoadContext(Path.Combine(folder, assembly));

        var plugin = context.LoadFromAssemblyPath(Path.Combine(folder, assembly));
        foreach (var reference in plugin.GetReferencedAssemblies())
        {
            var loaded = context.LoadFromAssemblyName(reference);
            var own = File.Exists(Path.Combine(folder, reference.Name + ".dll"));
            Assert.Same(own ? context : AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(loaded));
        }
    }

    [Fact]
    public void The_api_names_only_its_own_types()
    {
        var leaks = Api.Leaks();
        Assert.True(leaks.Count == 0, "Named by the API but not part of it:\n" + string.Join("\n", leaks));
    }

    // ---------- The checks themselves ----------

    [Fact]
    public void A_missing_member_type_or_constructor_is_noticed()
    {
        ApiUse real = new("Atoll.Core", "Atoll.Core.Localization.L", "static T(string, string) : string");
        ApiUse[] gone =
        [
            real with { Member = "static T(string) : string" },
            real with { Type = "Atoll.Core.Localization.Gone", Member = null },
            new("Atoll.Sdk", "Atoll.Sdk.EditorDiagnostic", ".ctor(int32, int32) : void"),
            new("Atoll.Sdk", "Atoll.Sdk.IIdeHost", "Gone() : void"),
        ];

        Assert.Equal(gone.Select(u => u.ToString()), Api.Missing([real, .. gone]));
    }

    [Fact]
    public void Only_changes_that_break_a_plugin_count()
    {
        string[] before = ["A | A.IFace | type | interface", "A | A.IFace | member | Old() : void", "A | A.IHost | type | interface"];
        string[] added =
        [
            .. before,
            "A | A.IFace | member | WithBody() : void",
            "A | A.IHost | member | New() : void", "A | A.IHost | abstract | New() : void",
            "A | A.INew | type | interface", "A | A.INew | member | X() : void", "A | A.INew | abstract | X() : void",
        ];
        var host = new HashSet<string> { "A.IHost" };

        Assert.Empty(ApiSurface.Breaks(before, added, host));
        Assert.Single(ApiSurface.Breaks(before, [.. added, "A | A.IFace | abstract | WithBody() : void"], host));
        Assert.Single(ApiSurface.Breaks(before, [before[0], before[2]], host));
    }
}
