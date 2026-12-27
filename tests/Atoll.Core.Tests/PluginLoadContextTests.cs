using System.Reflection;
using System.Reflection.Emit;
using Atoll.Core.Plugins;

namespace Atoll.Core.Tests;

/// <summary>Real assemblies, made here: a library in two versions and two plugins, each built with its own.</summary>
public sealed class PluginLoadContextTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("atoll-load-").FullName;

    [Fact]
    public void Two_plugins_use_their_own_versions_of_a_library()
    {
        Assert.Equal("1", Ask(MakePlugin("one", 1)));
        Assert.Equal("2", Ask(MakePlugin("two", 2)));
    }

    [Theory]
    [InlineData("Atoll.Sdk", true)]
    [InlineData("Avalonia", true)]
    [InlineData("Avalonia.Controls", true)]
    [InlineData("System.Text.Json", true)]
    [InlineData("Atollish", false)]
    [InlineData("Newtonsoft.Json", false)]
    [InlineData("Microsoft.Data.Sqlite", false)]
    [InlineData("Microsoft.Extensions.Logging.Abstractions", false)]
    public void What_the_plugin_and_the_ide_talk_through_is_the_ides(string assembly, bool shared) =>
        Assert.Equal(shared, PluginLoadContext.IsShared(assembly));

    [Fact]
    public void The_ides_types_are_the_same_in_a_plugin()
    {
        // A copy of Atoll.Core next to the plugin must not win over the one in use.
        var plugin = MakePlugin("three", 1);
        File.Copy(typeof(ApiRange).Assembly.Location, Path.Combine(Path.GetDirectoryName(plugin)!, "Atoll.Core.dll"));

        Assert.Same(typeof(ApiRange).Assembly, new PluginLoadContext(plugin).LoadFromAssemblyName(new AssemblyName("Atoll.Core")));
    }

    private static string Ask(string plugin) =>
        (string)new PluginLoadContext(plugin).LoadFromAssemblyPath(plugin).GetType("Entry")!.GetMethod("Ask")!.Invoke(null, null)!;

    /// <summary>Entry.Ask() returns what Library.Answer() of the library next to it says: its version.</summary>
    private string MakePlugin(string name, int libraryVersion)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;
        var library = new PersistedAssemblyBuilder(new AssemblyName("AtollTestLibrary") { Version = new Version(libraryVersion, 0) }, typeof(object).Assembly);
        var answer = Method(library, "Library", "Answer", il => il.Emit(OpCodes.Ldstr, libraryVersion.ToString()));
        library.Save(Path.Combine(folder, "AtollTestLibrary.dll"));

        var plugin = new PersistedAssemblyBuilder(new AssemblyName("AtollTestPlugin." + name), typeof(object).Assembly);
        Method(plugin, "Entry", "Ask", il => il.Emit(OpCodes.Call, answer));
        var path = Path.Combine(folder, name + ".dll");
        plugin.Save(path);
        return path;
    }

    private static MethodInfo Method(PersistedAssemblyBuilder assembly, string type, string name, Action<ILGenerator> body)
    {
        var builder = assembly.DefineDynamicModule(type).DefineType(type, TypeAttributes.Public | TypeAttributes.Class);
        var method = builder.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static, typeof(string), Type.EmptyTypes);
        var il = method.GetILGenerator();
        body(il);
        il.Emit(OpCodes.Ret);
        builder.CreateType();
        return method;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Loaded assemblies stay open until the process ends.
        }
    }
}
