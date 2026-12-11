using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Atoll.Core.Languages;

/// <summary>
/// Settings other plugins add to a language server of a language plugin: the WordPress plugin turns on
/// Intelephense's WordPress stubs in a WordPress folder, without the PHP plugin knowing about WordPress.
/// They are merged over the server's own settings (<see cref="Merge"/>); a running server is told.
/// </summary>
public sealed class ServerSettingsExtras
{
    private readonly List<(string ServerId, JsonObject Settings)> _items = new();

    /// <summary>The extra settings of this server id changed (UI thread).</summary>
    public event Action<string>? Changed;

    /// <summary>Adds settings for the server with this id (a "languageServers" id, e.g. "php"); dispose to take them back.</summary>
    public IDisposable Add(string serverId, JsonObject settings)
    {
        var item = (serverId, (JsonObject)settings.DeepClone());
        _items.Add(item);
        Changed?.Invoke(serverId);
        return new Removal(() =>
        {
            if (_items.Remove(item))
            {
                Changed?.Invoke(serverId);
            }
        });
    }

    public IReadOnlyList<JsonObject> For(string serverId) =>
        _items.Where(i => string.Equals(i.ServerId, serverId, StringComparison.OrdinalIgnoreCase)).Select(i => i.Settings).ToList();

    /// <summary>
    /// <paramref name="settings"/> with the extras laid over it: objects are merged key by key, arrays are
    /// joined without repeats (so "stubs": ["wordpress"] adds to the server's list instead of replacing it),
    /// anything else is replaced. The inputs are not changed.
    /// </summary>
    public static JsonObject? Merge(JsonObject? settings, IEnumerable<JsonObject> extras)
    {
        var result = settings?.DeepClone() as JsonObject;
        foreach (var extra in extras)
        {
            result ??= new JsonObject();
            MergeInto(result, extra);
        }

        return result;
    }

    private static void MergeInto(JsonObject target, JsonObject extra)
    {
        foreach (var (key, value) in extra)
        {
            var existing = target[key];
            if (existing is JsonObject targetObject && value is JsonObject extraObject)
            {
                MergeInto(targetObject, extraObject);
            }
            else if (existing is JsonArray targetArray && value is JsonArray extraArray)
            {
                var seen = targetArray.Select(n => n?.ToJsonString()).ToHashSet();
                foreach (var item in extraArray)
                {
                    if (seen.Add(item?.ToJsonString()))
                    {
                        targetArray.Add(item?.DeepClone());
                    }
                }
            }
            else
            {
                target[key] = value?.DeepClone();
            }
        }
    }

    private sealed class Removal(Action remove) : IDisposable
    {
        private Action? _remove = remove;

        public void Dispose()
        {
            _remove?.Invoke();
            _remove = null;
        }
    }
}
