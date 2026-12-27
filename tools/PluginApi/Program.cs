using PluginApi;

// lines <folder with the IDE's assemblies>            the promised API, one fact a line
// uses <plugin.dll | package.zip>                     what a plugin uses of the IDE
// check <folder with the IDE's assemblies> <plugin>   what of it is missing or not promised; exit code 1 if anything
// snapshot <folder> <api folder> <version>           writes the API as <api folder>/<version>.txt
// seal <api folder> <version>                         the version is released: its file must not change any more
// record <folder with packages> <published folder>    writes what each published plugin with an assembly uses
// leaks <folder>                                      types named by the API that are not part of it
static IReadOnlyList<ApiUse> Uses(string path) =>
    path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? PluginUses.OfPackage(path) : PluginUses.OfAssembly(path);

switch (args)
{
    case ["lines", var folder]:
        Print(ApiSurface.Read(folder).Lines());
        return 0;
    case ["uses", var plugin]:
        Print(Uses(plugin).Select(u => u.ToString()));
        return 0;
    case ["snapshot", var folder, var apiFolder, var version]:
        ApiFiles.Write(Path.Combine(apiFolder, version + ".txt"), ApiSurface.Read(folder).Lines());
        return 0;
    case ["seal", var apiFolder, var version]:
        ApiFiles.Seal(apiFolder, int.Parse(version));
        return 0;
    case ["record", var packages, var published]:
        foreach (var zip in Directory.EnumerateFiles(packages, "*.zip"))
        {
            if (Uses(zip) is { Count: > 0 } used)
            {
                var file = Path.Combine(published, Path.GetFileNameWithoutExtension(zip) + ".txt");
                ApiFiles.Write(file, used.Select(u => u.ToString()).Prepend("apiVersion " + PluginUses.ApiVersionOf(zip)));
                Console.WriteLine(file);
            }
        }

        return 0;
    case ["leaks", var folder]:
        Print(ApiSurface.Read(folder).Leaks());
        return 0;
    case ["check", var folder, var plugin]:
        var api = ApiSurface.Read(folder);
        var uses = Uses(plugin);
        var problems = api.Missing(uses).Select(u => "missing: " + u)
            .Concat(api.NotPromised(uses).Select(t => "not part of the plugin API: " + t)).ToList();
        Print(problems);
        return problems.Count == 0 ? 0 : 1;
    default:
        Console.Error.WriteLine("PluginApi lines <ide folder> | snapshot <ide folder> <api folder> <version> | seal <api folder> <version> | record <zips> <published folder> | uses <plugin.dll|.zip> | check <ide folder> <plugin.dll|.zip> | leaks <ide folder>");
        return 2;
}

static void Print(IEnumerable<string> lines)
{
    foreach (var line in lines)
    {
        Console.WriteLine(line);
    }
}
