using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace PluginApi;

/// <summary>Something of the IDE's assemblies that a plugin's assembly refers to; no member: the type itself.</summary>
public sealed record ApiUse(string Assembly, string Type, string? Member)
{
    public override string ToString() => Member is null ? $"{Assembly} | {Type}" : $"{Assembly} | {Type} | {Member}";

    public static ApiUse Parse(string line)
    {
        var parts = line.Split(" | ");
        return new ApiUse(parts[0], parts[1], parts.Length > 2 ? parts[2] : null);
    }
}

/// <summary>What a plugin uses of the IDE, from the references in its metadata.</summary>
public static class PluginUses
{
    /// <summary>The IDE's assemblies a plugin may refer to.</summary>
    public static readonly IReadOnlyList<string> Assemblies = ["Atoll.Sdk", "Atoll.Core", "Atoll.Languages"];

    public static IReadOnlyList<ApiUse> OfAssembly(string path) => OfAssembly(File.ReadAllBytes(path));

    /// <summary>All assemblies of a plugin's package that refer to the IDE.</summary>
    public static IReadOnlyList<ApiUse> OfPackage(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        var uses = new HashSet<ApiUse>();
        foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = entry.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            uses.UnionWith(OfAssembly(bytes.ToArray()));
        }

        return Sorted(uses);
    }

    /// <summary>"apiVersion" of the package's plugin.json; 1 when it has none.</summary>
    public static int ApiVersionOf(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        using var stream = archive.GetEntry("plugin.json")!.Open();
        using var manifest = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return manifest.RootElement.TryGetProperty("apiVersion", out var version) ? version.GetInt32() : 1;
    }

    private static IReadOnlyList<ApiUse> OfAssembly(byte[] bytes)
    {
        using var pe = new PEReader(new MemoryStream(bytes));
        if (!pe.HasMetadata)
        {
            return []; // a native library
        }

        var reader = pe.GetMetadataReader();
        var uses = new HashSet<ApiUse>();
        foreach (var handle in reader.TypeReferences)
        {
            if (AssemblyOf(reader, handle) is { } assembly)
            {
                uses.Add(new ApiUse(assembly, TypeNames.Of(reader, handle), null));
            }
        }

        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (OpenType(reader, member.Parent) is not { } parent || AssemblyOf(reader, parent) is not { } assembly)
            {
                continue;
            }

            var name = reader.GetString(member.Name);
            var text = member.GetKind() == MemberReferenceKind.Method
                ? TypeNames.Method(name, member.DecodeMethodSignature(TypeNames.Instance, null))
                : TypeNames.Field(name, member.DecodeFieldSignature(TypeNames.Instance, null));
            uses.Add(new ApiUse(assembly, TypeNames.Of(reader, parent), text));
        }

        return Sorted(uses);
    }

    private static IReadOnlyList<ApiUse> Sorted(IEnumerable<ApiUse> uses) =>
        uses.OrderBy(u => u.ToString(), StringComparer.Ordinal).ToList();

    /// <summary>The type a member belongs to; for List&lt;int&gt; — List.</summary>
    private static TypeReferenceHandle? OpenType(MetadataReader reader, EntityHandle parent)
    {
        if (parent.Kind == HandleKind.TypeReference)
        {
            return (TypeReferenceHandle)parent;
        }

        if (parent.Kind != HandleKind.TypeSpecification)
        {
            return null;
        }

        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
        {
            return null;
        }

        blob.ReadCompressedInteger(); // class or value type
        var open = blob.ReadTypeHandle();
        return open.Kind == HandleKind.TypeReference ? (TypeReferenceHandle)open : null;
    }

    private static string? AssemblyOf(MetadataReader reader, TypeReferenceHandle handle)
    {
        var scope = reader.GetTypeReference(handle).ResolutionScope;
        while (scope.Kind == HandleKind.TypeReference)
        {
            scope = reader.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
        }

        if (scope.Kind != HandleKind.AssemblyReference)
        {
            return null;
        }

        var name = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
        return Assemblies.Contains(name) ? name : null;
    }
}
