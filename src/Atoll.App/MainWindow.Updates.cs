using System;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Settings;
using Atoll.Core.Updates;

namespace Atoll.App;

/// <summary>
/// A newer Atoll: once a day, a few seconds after the start (not to slow it), GitHub is asked in the background;
/// a newer release shows a banner with Download (the release page in the browser), Not Now and Skip This Version.
/// Off in "About" (<see cref="AppSettings.CheckForUpdates"/>).
/// </summary>
public partial class MainWindow
{
    /// <summary>The running version, "0.2.0" (Version in Atoll.App.csproj).</summary>
    public static string AppVersion
    {
        get
        {
            var v = typeof(MainWindow).Assembly.GetName().Version;
            return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    private void ScheduleUpdateCheck()
    {
        if (!_settings.CheckForUpdates
            || _settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < UpdateCheck.Interval)
        {
            return;
        }

        _ = CheckForUpdatesAsync(TimeSpan.FromSeconds(10), fromUser: false);
    }

    /// <param name="fromUser">From "About": says "you have the latest" too, and offers a skipped version again.</param>
    private async Task CheckForUpdatesAsync(TimeSpan delay, bool fromUser)
    {
        await Task.Delay(delay);
        AvailableUpdate? update;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            update = await UpdateCheck.FindAsync(Atoll.Languages.Lsp.VerifiedDownload.Http, AppVersion, timeout.Token);
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            if (fromUser)
            {
                StatusText.Text = L.T("updates.failed", "Could not check for updates: {0}", e.Message);
            }

            return;
        }

        _settings.LastUpdateCheckUtc = DateTime.UtcNow;
        SettingsStore.Save(_settings);
        if (update is null || !fromUser && update.Version == _settings.SkippedVersion)
        {
            if (fromUser)
            {
                StatusText.Text = L.T("updates.latest", "You have the latest version: {0}", AppVersion);
            }

            return;
        }

        var answer = await ShowBanner("update",
            L.T("updates.available", "Atoll {0} is out (you have {1}).", update.Version, AppVersion),
            new[] { L.T("updates.download", "Download"), L.T("updates.notNow", "Not Now"), L.T("updates.skip", "Skip This Version") });
        switch (answer)
        {
            case 0:
                OpenInBrowser(update.PageUrl);
                break;
            case 2:
                _settings.SkippedVersion = update.Version;
                SettingsStore.Save(_settings);
                break;
        }
    }

    private void OpenInBrowser(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText.Text = L.T("updates.browserFailed", "Could not open the browser: {0}", e.Message);
        }
    }
}
