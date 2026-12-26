using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Atoll.Core.Settings;
using Atoll.Core.Updates;
using Microsoft.Win32;

namespace Atoll.App;

/// <summary>
/// The copy the installer made (installer/atoll.iss): it can be updated by a newer installer. A copy unpacked from the
/// .zip, or built from the source, cannot.
/// </summary>
internal static class InstalledCopy
{
    /// <summary>AppId of the installer.</summary>
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B1F3C2E-7A4D-4E5B-9C61-2F8A0D5E7B43}_is1";

    private static string AppFolder => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>Where installers are downloaded to.</summary>
    public static string UpdatesFolder => Path.Combine(SettingsStore.Folder, "updates");

    /// <summary>"x64" or "arm64", as in the installer's name; null when this copy was not installed.</summary>
    public static string? Architecture =>
        !OperatingSystem.IsWindows() || Directory.GetFiles(AppFolder, "unins*.exe").Length == 0 ? null
        : RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            _ => null,
        };

    /// <summary>
    /// Starts a checked installer over this copy: a small progress window, no questions; it starts the IDE again, also
    /// when it fails. Called when the window is closed and this process is about to end.
    /// </summary>
    /// <returns>False when it could not be started.</returns>
    public static bool Update(VerifiedSetup setup, Action<ProcessStartInfo> cleanEnvironment)
    {
        // Checked again right before the start, and kept open until then: the file cannot be replaced in between.
        using var file = IdeUpdater.OpenChecked(setup);
        if (file is null || Environment.ProcessPath is not { } program)
        {
            return false;
        }

        try
        {
            IdeUpdater.MarkStarted(UpdatesFolder, setup.Version);
            var logs = Path.Combine(SettingsStore.Folder, "logs");
            Directory.CreateDirectory(logs);
            // Not in the folder of the IDE: the installer replaces it.
            var start = new ProcessStartInfo(setup.Path) { UseShellExecute = false, WorkingDirectory = UpdatesFolder };
            foreach (var argument in new[]
                     {
                         "/SILENT", "/SP-", "/NORESTART", "/CLOSEAPPLICATIONS", "/NORESTARTAPPLICATIONS",
                         IsForAllUsers() ? "/ALLUSERS" : "/CURRENTUSER",
                         "/DIR=" + AppFolder,
                         "/LOG=" + Path.Combine(logs, "update.log"),
                         "/RELAUNCH=" + program,
                     })
            {
                start.ArgumentList.Add(argument);
            }

            cleanEnvironment(start);
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsForAllUsers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var key = Registry.LocalMachine.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") is string folder
               && string.Equals(folder.TrimEnd(Path.DirectorySeparatorChar), AppFolder, StringComparison.OrdinalIgnoreCase);
    }
}
