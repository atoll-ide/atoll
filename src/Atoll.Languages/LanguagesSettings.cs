using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Atoll.Core.Settings;

namespace Atoll.Languages;

/// <summary>What the plugin remembers: servers the user does not want to be asked about. %APPDATA%\Atoll\languages.json</summary>
public sealed class LanguagesSettings
{
    private static readonly string FilePath = Path.Combine(SettingsStore.Folder, "languages.json");

    private static readonly SharedJson Shared = new(FilePath);

    public HashSet<string> DeclinedServers { get; set; } = new();

    public static LanguagesSettings Load()
    {
        try
        {
            var settings = Shared.Read().Deserialize<LanguagesSettings>() ?? new LanguagesSettings();
            Shared.Known = JsonSerializer.SerializeToNode(settings);
            return settings;
        }
        catch (Exception)
        {
            return new LanguagesSettings();
        }
    }

    public void Save()
    {
        try
        {
            Shared.Save(JsonSerializer.SerializeToNode(this)!);
        }
        catch (Exception)
        {
            // Not critical: the question comes again next time.
        }
    }
}
