using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace PluginApi;

/// <summary>A public type of one of the IDE's assemblies.</summary>
public sealed class ApiType
{
    public required string Assembly { get; init; }

    public required string Name { get; init; }

    /// <summary>"class", "sealed class", "static class", "interface", "struct", "enum", "delegate".</summary>
    public required string Kind { get; init; }

    /// <summary>Has [PluginApi] itself, or is nested in a type that has it.</summary>
    public required bool IsMarked { get; init; }

    /// <summary>Members with [PluginApi] of their own; of a type that has no mark itself, only they are promised.</summary>
    public required IReadOnlySet<string> MarkedMembers { get; init; }

    /// <summary>All of Atoll.Sdk, the marked types, and the types with marked members.</summary>
    public bool IsPromised => IsPromisedWhole || MarkedMembers.Count > 0;

    public bool IsPromisedWhole => Assembly == "Atoll.Sdk" || IsMarked;

    public IReadOnlySet<string> PromisedMembers => IsPromisedWhole ? Members : MarkedMembers;

    /// <summary>The base type and the interfaces.</summary>
    public required IReadOnlyList<string> Parents { get; init; }

    /// <summary>Public and protected methods (properties and events are their accessors) and fields.</summary>
    public required IReadOnlySet<string> Members { get; init; }

    /// <summary>Members an implementation has to have: a new one breaks the types that implement this one.</summary>
    public required IReadOnlySet<string> Abstract { get; init; }

    /// <summary>"required" properties: a plugin compiled before one was added does not set it.</summary>
    public required IReadOnlySet<string> Required { get; init; }

    /// <summary>Values of an enum: they are copied into the plugin when it is compiled.</summary>
    public required IReadOnlyDictionary<string, string> EnumValues { get; init; }

    /// <summary>Every type named by the promised members and the parents, generic arguments too.</summary>
    public IEnumerable<string> Mentioned() =>
        PromisedMembers.Select(m => m[(m.IndexOfAny(['(', ':']) is var i && i >= 0 ? i : 0)..]).Concat(IsPromisedWhole ? Parents : [])
            .SelectMany(text => text.Split(['(', ')', ',', '<', '>', '[', ']', '&', '*', ' ', ':'], StringSplitOptions.RemoveEmptyEntries))
            .Distinct();
}

/// <summary>The public types of one assembly, read from its metadata.</summary>
public static class ApiAssembly
{
    public const string Marker = "PluginApiAttribute";

    public static IReadOnlyList<ApiType> Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
        var types = new List<ApiType>();
        foreach (var handle in reader.TypeDefinitions)
        {
            if (IsVisible(reader, handle))
            {
                types.Add(ReadType(reader, assembly, handle));
            }
        }

        return types;
    }

    private static bool IsVisible(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        return (type.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem =>
                IsVisible(reader, type.GetDeclaringType()),
            _ => false,
        };
    }

    private static ApiType ReadType(MetadataReader reader, string assembly, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var baseType = type.BaseType.IsNil ? "" : TypeNames.Of(reader, type.BaseType);
        var kind = KindOf(type.Attributes, baseType);
        var parents = type.GetInterfaceImplementations()
            .Select(i => TypeNames.Of(reader, reader.GetInterfaceImplementation(i).Interface)).ToList();
        if (baseType.Length > 0 && kind is not ("enum" or "struct" or "delegate") && baseType != "System.Object")
        {
            parents.Insert(0, baseType);
        }

        var members = new HashSet<string>();
        var mustImplement = new HashSet<string>();
        var marked = new HashSet<string>();
        var markedAccessors = MarkedAccessors(reader, type);
        foreach (var methodHandle in type.GetMethods())
        {
            var method = reader.GetMethodDefinition(methodHandle);
            if (!IsVisible(method.Attributes))
            {
                continue;
            }

            var text = TypeNames.Method(reader.GetString(method.Name), method.DecodeSignature(TypeNames.Instance, null));
            members.Add(text);
            if (markedAccessors.Contains(methodHandle) || Has(reader, method.GetCustomAttributes(), Marker))
            {
                marked.Add(text);
            }

            if ((method.Attributes & MethodAttributes.Abstract) != 0)
            {
                mustImplement.Add(text);
            }
        }

        var values = new Dictionary<string, string>();
        var required = new HashSet<string>();
        foreach (var fieldHandle in type.GetFields())
        {
            var field = reader.GetFieldDefinition(fieldHandle);
            var name = reader.GetString(field.Name);
            if (!IsVisible((MethodAttributes)(int)(field.Attributes & FieldAttributes.FieldAccessMask)) || name == "value__")
            {
                continue;
            }

            if (kind == "enum")
            {
                var constant = reader.GetConstant(field.GetDefaultValue());
                values[name] = reader.GetBlobReader(constant.Value).ReadConstant(constant.TypeCode)?.ToString() ?? "";
            }

            // Not told apart: a reference to a field does not say whether it is static.
            var text = TypeNames.Field(name, field.DecodeSignature(TypeNames.Instance, null));
            members.Add(text);
            if (Has(reader, field.GetCustomAttributes(), Marker))
            {
                marked.Add(text);
            }

            if (Has(reader, field.GetCustomAttributes(), "RequiredMemberAttribute"))
            {
                required.Add(name);
            }
        }

        foreach (var propertyHandle in type.GetProperties())
        {
            var property = reader.GetPropertyDefinition(propertyHandle);
            if (Has(reader, property.GetCustomAttributes(), "RequiredMemberAttribute"))
            {
                required.Add(reader.GetString(property.Name));
            }
        }

        return new ApiType
        {
            Assembly = assembly,
            Name = TypeNames.Instance.GetTypeFromDefinition(reader, handle, 0),
            Kind = kind,
            IsMarked = IsMarked(reader, handle),
            MarkedMembers = marked,
            Parents = parents,
            Members = members,
            Abstract = mustImplement,
            Required = required,
            EnumValues = values,
        };
    }

    /// <summary>The get/set and add/remove methods of the marked properties and events.</summary>
    private static HashSet<MethodDefinitionHandle> MarkedAccessors(MetadataReader reader, TypeDefinition type)
    {
        var marked = new HashSet<MethodDefinitionHandle>();
        foreach (var property in type.GetProperties().Select(reader.GetPropertyDefinition).Where(p => Has(reader, p.GetCustomAttributes(), Marker)))
        {
            marked.UnionWith([property.GetAccessors().Getter, property.GetAccessors().Setter]);
        }

        foreach (var evt in type.GetEvents().Select(reader.GetEventDefinition).Where(e => Has(reader, e.GetCustomAttributes(), Marker)))
        {
            marked.UnionWith([evt.GetAccessors().Adder, evt.GetAccessors().Remover]);
        }

        return marked;
    }

    private static string KindOf(TypeAttributes attributes, string baseType)
    {
        if ((attributes & TypeAttributes.Interface) != 0)
        {
            return "interface";
        }

        return baseType switch
        {
            "System.Enum" => "enum",
            "System.ValueType" => "struct",
            "System.MulticastDelegate" => "delegate",
            _ => (attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed)) switch
            {
                TypeAttributes.Abstract | TypeAttributes.Sealed => "static class",
                TypeAttributes.Abstract => "abstract class",
                TypeAttributes.Sealed => "sealed class",
                _ => "class",
            },
        };
    }

    private static bool IsVisible(MethodAttributes attributes) =>
        (attributes & MethodAttributes.MemberAccessMask) is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;

    private static bool IsMarked(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        return Has(reader, type.GetCustomAttributes(), Marker)
               || (!type.GetDeclaringType().IsNil && IsMarked(reader, type.GetDeclaringType()));
    }

    private static bool Has(MetadataReader reader, CustomAttributeHandleCollection attributes, string name) => attributes.Any(handle =>
    {
        var constructor = reader.GetCustomAttribute(handle).Constructor;
        var owner = constructor.Kind == HandleKind.MemberReference
            ? reader.GetMemberReference((MemberReferenceHandle)constructor).Parent
            : reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType();
        return TypeNames.Of(reader, owner).EndsWith("." + name, StringComparison.Ordinal);
    });
}
