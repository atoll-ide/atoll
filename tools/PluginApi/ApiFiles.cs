using System.Security.Cryptography;
using System.Text;

namespace PluginApi;

/// <summary>The text files of tests/PluginApi.Tests: one per API version, and the hashes of the released ones.</summary>
public static class ApiFiles
{
    public const string Released = "released.txt";

    public static string[] Read(string file) => File.ReadAllLines(file);

    public static void Write(string file, IEnumerable<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, string.Join("\n", lines) + "\n");
    }

    /// <summary>The same with any line endings: git may change them.</summary>
    public static string HashOf(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines))));

    /// <summary>Released version → the hash its file had.</summary>
    public static IReadOnlyDictionary<int, string> ReleasedIn(string folder)
    {
        var file = Path.Combine(folder, Released);
        return File.Exists(file)
            ? File.ReadAllLines(file).Select(l => l.Split(' ')).Where(p => p.Length == 2).ToDictionary(p => int.Parse(p[0]), p => p[1])
            : new Dictionary<int, string>();
    }

    public static void Seal(string folder, int version)
    {
        var released = ReleasedIn(folder);
        if (released.ContainsKey(version))
        {
            throw new InvalidOperationException($"API {version} is already released.");
        }

        var hash = HashOf(Read(Path.Combine(folder, version + ".txt")));
        Write(Path.Combine(folder, Released), released.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}").Append($"{version} {hash}"));
    }
}
