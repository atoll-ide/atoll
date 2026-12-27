using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace Atoll.Core.Plugins;

/// <summary>
/// Where one plugin's assembly and its own libraries are loaded: two plugins may bring different versions of the
/// same library, and a library the IDE happens to use too does not replace the plugin's copy. What the plugin and
/// the IDE talk through — the IDE's assemblies, Avalonia, .NET — is always the IDE's copy, so the types are the same.
/// </summary>
public sealed class PluginLoadContext : AssemblyLoadContext
{
    private static readonly string[] Shared = ["Atoll", "Avalonia", "AvaloniaEdit", "SkiaSharp", "HarfBuzzSharp", "MicroCom", "System", "Microsoft.CSharp", "Microsoft.Win32", "mscorlib", "netstandard"];

    private readonly AssemblyDependencyResolver _resolver;

    /// <param name="assemblyPath">The plugin's assembly; its libraries are next to it.</param>
    public PluginLoadContext(string assemblyPath) : base(System.IO.Path.GetFileNameWithoutExtension(assemblyPath))
    {
        _resolver = new AssemblyDependencyResolver(assemblyPath);

        // Asked last: a library with a shared name that the IDE does not have (System.Reactive).
        Resolving += (_, name) => FromPlugin(name);
    }

    /// <summary>The IDE's copy is used, whatever the plugin has in its folder.</summary>
    public static bool IsShared(string assembly) =>
        Shared.Any(s => assembly.StartsWith(s, StringComparison.OrdinalIgnoreCase) && (assembly.Length == s.Length || assembly[s.Length] == '.'));

    protected override Assembly? Load(AssemblyName name) => name.Name is { } simple && IsShared(simple) ? null : FromPlugin(name);

    /// <summary>A native library in the plugin's folder (runtimes/win-x64/native).</summary>
    protected override IntPtr LoadUnmanagedDll(string name) =>
        _resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;

    private Assembly? FromPlugin(AssemblyName name) =>
        _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
}
