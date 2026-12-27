using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

public class BundlesTests
{
    private const string Sha = "0000000000000000000000000000000000000000000000000000000000000000";

    private static readonly string IndexPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "catalog", "index.json"));

    private static readonly string Json = $$"""
        {
          "format": 1,
          "plugins": [
            { "id": "lang-cpp", "version": "1.4.0", "url": "lang-cpp.zip", "sha256": "{{Sha}}", "size": 100,
              "tools": [ { "id": "llvm-mingw", "name": "Свободный компилятор", "sizes": { "win-x64": 191000000, "win-arm64": 186000000 } },
                         { "id": "cmake", "sizes": { "win-x64": 56000000 } } ] },
            { "id": "lang-html", "version": "1.0.0", "url": "lang-html.zip", "sha256": "{{Sha}}", "size": 20 },
            { "id": "lang-css", "version": "1.0.0", "url": "lang-css.zip", "sha256": "{{Sha}}", "size": 30 },
            { "id": "lang-future", "version": "1.0.0", "apiVersion": 99, "url": "f.zip", "sha256": "{{Sha}}", "size": 5 }
          ],
          "bundles": [
            { "id": "web", "name": "Веб", "description": "HTML и CSS", "plugins": [ "lang-html", "lang-css", "lang-not-released" ] },
            { "id": "cpp", "name": "C++", "plugins": [ "lang-cpp", "lang-future" ], "tools": [ "llvm-mingw", "cmake", "python" ] },
            { "id": "empty", "plugins": [ "lang-nothing" ] },
            { "id": "web", "name": "дубль", "plugins": [ "lang-html" ] },
            { "name": "без id", "plugins": [ "lang-html" ] }
          ]
        }
        """;

    private static CatalogIndex Catalog()
    {
        var plugins = PluginCatalog.Parse(Json, IndexPath);
        return new CatalogIndex(plugins, System.DateTime.UtcNow, IndexPath) { Bundles = PluginCatalog.ParseBundles(Json, plugins) };
    }

    [Fact]
    public void Bundles_KeepOnlyWhatTheCatalogHas()
    {
        var bundles = Catalog().Bundles;

        Assert.Equal(new[] { "web", "cpp" }, bundles.Select(b => b.Id));
        Assert.Equal(new[] { "lang-html", "lang-css" }, bundles[0].Plugins);
        Assert.Equal("HTML и CSS", bundles[0].Description);
        Assert.Equal(new[] { "llvm-mingw", "cmake" }, bundles[1].Tools); // python: no plugin of the bundle has it
    }

    [Fact]
    public void Tools_AreRead_WithSizesPerPlatform()
    {
        var cpp = Catalog().Plugins.Single(p => p.Id == "lang-cpp");

        Assert.Equal(2, cpp.Tools.Count);
        Assert.Equal("Свободный компилятор", cpp.Tools[0].Name);
        Assert.Equal(186000000, cpp.Tools[0].SizeFor("WIN-ARM64"));
        Assert.Equal("cmake", cpp.Tools[1].Name);
        Assert.Equal(0, cpp.Tools[1].SizeFor("win-arm64"));
    }

    [Fact]
    public void OldIndex_WithoutBundles_HasNone()
    {
        var json = $$"""{ "plugins": [ { "id": "lang-html", "url": "a.zip", "sha256": "{{Sha}}" } ] }""";

        Assert.Empty(PluginCatalog.ParseBundles(json, PluginCatalog.Parse(json, IndexPath)));
        Assert.Empty(PluginCatalog.ParseBundles("not json", new List<CatalogEntry>()));
    }

    [Fact]
    public void Plan_DownloadsMissing_EnablesTurnedOff_SkipsTurnedOn()
    {
        var installed = new Dictionary<string, bool> { ["lang-html"] = false, ["lang-css"] = true };
        var plan = BundlePlanner.Plan(Catalog(), new[] { "web", "cpp" }, installed, new string[0], _ => false, "win-x64", supportedApi: new ApiRange(1, 2));

        Assert.Equal(new[] { "lang-html" }, plan.Enable);
        Assert.Equal(new[] { "lang-cpp" }, plan.Download.Select(e => e.Id)); // lang-future needs a newer IDE
        Assert.Empty(plan.Tools);
        Assert.Equal(100, plan.DownloadBytes);
        Assert.Equal(2, plan.PluginCount);
    }

    [Fact]
    public void Plan_TickedTools_OfChosenBundles_NotPresent_CountInTheSize()
    {
        var none = new Dictionary<string, bool>();
        var plan = BundlePlanner.Plan(Catalog(), new[] { "cpp" }, none, new[] { "LLVM-MinGW", "cmake" }, id => id == "cmake", "win-x64", new ApiRange(1, 2));

        Assert.Equal(new[] { "llvm-mingw" }, plan.Tools.Select(t => t.Id));
        Assert.Equal(100 + 191000000, plan.DownloadBytes);

        var webOnly = BundlePlanner.Plan(Catalog(), new[] { "web" }, none, new[] { "llvm-mingw" }, _ => false, "win-x64", new ApiRange(1, 2));
        Assert.Empty(webOnly.Tools); // ticked, but the bundle that offers it is not chosen
    }

    [Fact]
    public async System.Threading.Tasks.Task Bundles_AreInTheKeptCopy_ForOfflineStarts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "atoll-bundles-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var index = Path.Combine(dir, "index.json");
            File.WriteAllText(index, Json);
            var fresh = await new PluginCatalog(Path.Combine(dir, "cache")).RefreshAsync(index, System.Threading.CancellationToken.None);
            var kept = new PluginCatalog(Path.Combine(dir, "cache")).Cached();

            Assert.Equal(2, fresh.Bundles.Count);
            Assert.NotNull(kept);
            Assert.Equal(fresh.Bundles.Select(b => b.Id), kept.Bundles.Select(b => b.Id));
            Assert.Equal(2, kept.Plugins.Single(p => p.Id == "lang-cpp").Tools.Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Plan_NothingChosen_IsEmpty()
    {
        Assert.True(BundlePlanner.Plan(Catalog(), new string[0], new Dictionary<string, bool>(), new string[0], _ => false, "win-x64", new ApiRange(1, 2)).IsEmpty);
    }
}
