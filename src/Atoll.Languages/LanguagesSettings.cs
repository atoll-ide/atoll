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

    public HashSet<string> DeclinedServers { get; set; } = new();

    public static LanguagesSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<LanguagesSettings>(File.ReadAllText(FilePath)) ?? new LanguagesSettings()
                : new LanguagesSettings();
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
            Directory.CreateDirectory(SettingsStore.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // Not critical: the question comes again next time.
        }
    }
}
