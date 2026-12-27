namespace PluginApi;

/// <summary>
/// What the IDE promises to plugins: all public types of Atoll.Sdk, and the types and members with [PluginApi] in
/// Atoll.Core and Atoll.Languages.
/// </summary>
public sealed class ApiSurface
{
    private readonly Dictionary<string, ApiType> _all;

    public ApiSurface(IEnumerable<ApiType> types) => _all = types.ToDictionary(t => t.Assembly + "|" + t.Name);

    /// <param name="folder">The folder with Atoll.Sdk.dll, Atoll.Core.dll and Atoll.Languages.dll.</param>
    public static ApiSurface Read(string folder) =>
        new(PluginUses.Assemblies.SelectMany(name => ApiAssembly.Read(Path.Combine(folder, name + ".dll"))));

    public IEnumerable<ApiType> Promised => _all.Values.Where(t => t.IsPromised);

    public ApiType? Find(string assembly, string type) => _all.GetValueOrDefault(assembly + "|" + type);

    /// <summary>
    /// The API as sorted lines, one fact each, so that a change is a changed line. "type", "base" and "member" may
    /// only be added; "abstract" and "required" may only be taken away (see <see cref="Breaks"/>).
    /// </summary>
    public IReadOnlyList<string> Lines()
    {
        var lines = new List<string>();
        foreach (var type in Promised.OrderBy(t => t.Assembly + "|" + t.Name, StringComparer.Ordinal))
        {
            var name = type.Assembly + " | " + type.Name;
            lines.Add($"{name} | type | {type.Kind}");
            if (type.IsPromisedWhole)
            {
                lines.AddRange(type.Parents.Order(StringComparer.Ordinal).Select(p => $"{name} | base | {p}"));
            }

            lines.AddRange(type.PromisedMembers.Where(m => !IsNoise(m)).Order(StringComparer.Ordinal).Select(m =>
                $"{name} | member | {m}" + (type.EnumValues.TryGetValue(EnumName(m), out var value) ? " = " + value : "")));
            lines.AddRange(type.Abstract.Order(StringComparer.Ordinal).Select(m => $"{name} | abstract | {m}"));
            lines.AddRange(type.Required.Order(StringComparer.Ordinal).Select(m => $"{name} | required | {m}"));
        }

        return lines;
    }

    /// <summary>What would stop working in a plugin written for <paramref name="before"/>.</summary>
    /// <param name="implementedByIde">Interfaces only the IDE implements: they may get new members.</param>
    public static IReadOnlyList<string> Breaks(IReadOnlyCollection<string> before, IReadOnlyCollection<string> now, IReadOnlySet<string> implementedByIde)
    {
        var old = before.ToHashSet();
        var current = now.ToHashSet();
        var oldTypes = before.Select(l => Split(l).Type).ToHashSet();
        var breaks = before.Where(l => Split(l).Fact is "type" or "base" or "member" && !current.Contains(l))
            .Select(l => "gone or changed: " + l).ToList();
        foreach (var line in now.Where(l => !old.Contains(l)))
        {
            var (type, fact) = Split(line);
            if (oldTypes.Contains(type) && (fact == "required" || (fact == "abstract" && !implementedByIde.Contains(type))))
            {
                breaks.Add("plugins written before do not have it: " + line);
            }
        }

        return breaks;
    }

    /// <summary>Uses that have nothing behind them in these assemblies: the plugin would fail there.</summary>
    public IReadOnlyList<string> Missing(IEnumerable<ApiUse> uses) => uses.Where(u => !Exists(u)).Select(u => u.ToString()).ToList();

    /// <summary>Uses of public types and members that are not promised.</summary>
    public IReadOnlyList<string> NotPromised(IEnumerable<ApiUse> uses) =>
        uses.Where(u => Find(u.Assembly, u.Type) is { } type
                        && !(u.Member is null ? type.IsPromised : type.IsPromisedWhole || type.MarkedMembers.Contains(u.Member)))
            .Select(u => u.ToString()).ToList();

    /// <summary>Types that promised types name in their members but that are not promised themselves.</summary>
    public IReadOnlyList<string> Leaks()
    {
        var hidden = _all.Values.Where(t => !t.IsPromised).ToDictionary(t => t.Name, t => t.Assembly);
        return Promised.SelectMany(t => t.Mentioned().Where(hidden.ContainsKey).Select(m => $"{t.Name} -> {m}"))
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    private bool Exists(ApiUse use)
    {
        if (Find(use.Assembly, use.Type) is not { } type)
        {
            return false;
        }

        if (use.Member is null || type.Members.Contains(use.Member))
        {
            return true;
        }

        // Not declared here: maybe in a parent. A parent outside the IDE's assemblies (Avalonia, .NET) is not read,
        // but a constructor is never inherited.
        return !use.Member.StartsWith(".ctor(", StringComparison.Ordinal) && type.Parents.Any(p =>
        {
            var open = p.Split('<')[0];
            var parent = _all.Values.FirstOrDefault(t => t.Name == open);
            return parent is null
                ? type.Kind != "interface" && !open.StartsWith("System.", StringComparison.Ordinal)
                : Exists(new ApiUse(parent.Assembly, parent.Name, use.Member));
        });
    }

    private static (string Type, string Fact) Split(string line)
    {
        var parts = line.Split(" | ", 4);
        return (parts[1], parts[2]);
    }

    /// <summary>What the compiler writes for every record; nobody calls it by name.</summary>
    private static bool IsNoise(string member) =>
        member.StartsWith("PrintMembers(", StringComparison.Ordinal) || member.StartsWith("get_EqualityContract(", StringComparison.Ordinal)
        || member is "GetHashCode() : int32" or "ToString() : string" or "Equals(object) : boolean";

    private static string EnumName(string member) => member.Split(" : ")[0];
}
