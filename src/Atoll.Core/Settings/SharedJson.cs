using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Atoll.Core.Settings;

/// <summary>
/// A JSON file several windows of the IDE keep in memory and write. A window writes only what it changed itself:
/// its content is compared with what it knew before (<see cref="Known"/>), and just the differences go into the file
/// as it is now. So a window opened an hour ago does not bring back what another one has changed since.
/// </summary>
[method: PluginApi]
public sealed class SharedJson(string file)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public string FilePath { get; } = Path.GetFullPath(file);

    /// <summary>The content this window last took over, or wrote.</summary>
    [PluginApi]
    public JsonNode? Known
    {
        get
        {
            if (_later is { } later)
            {
                _later = null;
                _known = later();
            }

            return _known;
        }
        set => (_known, _later) = (value, null);
    }

    private JsonNode? _known;
    private Func<JsonNode?>? _later;

    /// <summary>Sets <see cref="Known"/> when it is first needed.</summary>
    public void KnownLater(Func<JsonNode?> known) => _later = known;

    /// <summary>The text of a file another window may be replacing at this moment.</summary>
    public static string ReadText(string file)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(15);
            }
        }
    }

    /// <summary>The file as it is now; null when it is missing or not JSON.</summary>
    /// <exception cref="IOException">It cannot be read at the moment.</exception>
    [PluginApi]
    public JsonNode? Read()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonNode.Parse(stream);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException)
            {
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(15); // being replaced
            }
        }
    }

    /// <summary>Writes this window's changes into the file.</summary>
    /// <param name="mine">The whole content as this window has it.</param>
    /// <param name="finish">A last word on the merged content before it is written.</param>
    /// <returns>What the file has now: this window's content with the changes of the others.</returns>
    /// <exception cref="IOException">Not written; the next save brings these changes too.</exception>
    [PluginApi]
    public JsonNode Save(JsonNode mine, Action<JsonNode>? finish = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var turn = SharedLock.Take(FilePath, TimeSpan.FromSeconds(3)) ?? throw new IOException("Another window is writing " + FilePath);
        var disk = Read();
        var merged = disk is null ? mine.DeepClone() : Merge(Known, mine, disk)!;
        finish?.Invoke(merged);
        if (disk is null || !JsonNode.DeepEquals(disk, merged))
        {
            WriteWhole(FilePath, merged.ToJsonString(Indented));
        }

        Known = mine.DeepClone();
        return merged;
    }

    /// <summary>Through a temporary file: another window reads the old content or the new one, never a half.</summary>
    [PluginApi]
    public static void WriteWhole(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = $"{file}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(temporary, text);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, file, overwrite: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10)
                {
                    Thread.Sleep(15); // someone is reading it
                }
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// The differences between <paramref name="known"/> and <paramref name="mine"/>, put into <paramref name="disk"/>.
    /// Objects go by property. Lists go by entry: what was added is added, what was removed is removed; entries that
    /// are objects are the same one when their "Id" (or "Path") is.
    /// </summary>
    public static JsonNode? Merge(JsonNode? known, JsonNode? mine, JsonNode? disk)
    {
        if (JsonNode.DeepEquals(known, mine))
        {
            return disk?.DeepClone();
        }

        if (JsonNode.DeepEquals(known, disk))
        {
            return mine?.DeepClone();
        }

        if (mine is JsonObject mineObject && disk is JsonObject diskObject)
        {
            var knownObject = known as JsonObject;
            var result = new JsonObject();
            foreach (var key in diskObject.Select(p => p.Key).Union(mineObject.Select(p => p.Key)))
            {
                var (before, now, there) = (knownObject?[key], mineObject[key], diskObject[key]);
                var removed = knownObject?.ContainsKey(key) == true && !mineObject.ContainsKey(key);
                if (removed && JsonNode.DeepEquals(before, there))
                {
                    continue;
                }

                // Not in the file, and not a change of this window: an older version wrote it, or another window took it
                // out. Not a null: where a number or a yes/no is expected, one makes the whole file unreadable.
                if (!diskObject.ContainsKey(key) && knownObject?.ContainsKey(key) == true && JsonNode.DeepEquals(before, now))
                {
                    continue;
                }

                if (Merge(before, now, there) is { } value)
                {
                    result[key] = value;
                }
                else if (mineObject.ContainsKey(key) || (diskObject.ContainsKey(key) && !removed))
                {
                    result[key] = null;
                }
            }

            return result;
        }

        if (mine is JsonArray mineArray && disk is JsonArray diskArray
            && ByKey(known as JsonArray ?? []) is { } was && ByKey(mineArray) is { } have && ByKey(diskArray) is { } there2)
        {
            var result = new JsonArray();
            foreach (var (key, item) in there2)
            {
                if (have.TryGetValue(key, out var ours))
                {
                    result.Add(was.TryGetValue(key, out var before) ? Merge(before, ours, item) : ours?.DeepClone());
                }
                else if (!was.ContainsKey(key))
                {
                    result.Add(item?.DeepClone()); // another window added it
                }
            }

            foreach (var (key, item) in have)
            {
                if (!there2.ContainsKey(key) && (!was.TryGetValue(key, out var before) || !JsonNode.DeepEquals(before, item)))
                {
                    result.Add(item?.DeepClone());
                }
            }

            return result;
        }

        return mine?.DeepClone();
    }

    /// <summary>The entries by what they are, in their order; null when two are the same (then the list goes as a whole).</summary>
    private static OrderedDictionary<string, JsonNode?>? ByKey(JsonArray array)
    {
        var result = new OrderedDictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var item in array)
        {
            var id = item is JsonObject o ? o["Id"] ?? o["id"] ?? o["Path"] : null;
            if (!result.TryAdd(id is null ? "=" + item?.ToJsonString() : "#" + id.ToJsonString(), item))
            {
                return null;
            }
        }

        return result;
    }
}
