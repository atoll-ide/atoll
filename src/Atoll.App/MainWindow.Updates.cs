using System;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Plugins;
using Atoll.Core.Settings;
using Atoll.Core.Updates;
using Atoll.App.Editor;

namespace Atoll.App;

/// <summary>
/// A newer Atoll: once a day, a few seconds after the start (not to slow it), GitHub is asked in the background;
/// a newer release shows a strip with Update, Not Now and Skip This Version. Update leads to "About", where the new
/// version is downloaded, checked and installed (<see cref="IdeUpdater"/>, <see cref="InstalledCopy"/>), each step
/// only at a click. The daily question can be turned off there (<see cref="AppSettings.CheckForUpdates"/>).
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

    private IdeUpdater? _updater;

    private IdeUpdater Updater
    {
        get
        {
            if (_updater is null)
            {
                var http = Atoll.Languages.Lsp.VerifiedDownload.Http;
                _updater = new IdeUpdater(AppVersion, InstalledCopy.Architecture, InstalledCopy.UpdatesFolder, CatalogSignature.TrustedKeys,
                    async cancel =>
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        timeout.CancelAfter(TimeSpan.FromSeconds(20));
                        return await UpdateCheck.FindAsync(http, AppVersion, timeout.Token);
                    },
                    http.GetStreamAsync);
            }

            return _updater;
        }
    }

    private void ScheduleUpdateCheck()
    {
        // Only the first window: another one may be downloading an update right now.
        if (WindowLink.Plan.IsFirst && IdeUpdater.FinishPrevious(InstalledCopy.UpdatesFolder, AppVersion) is { } failed)
        {
            Updater.Report(L.T("updates.notInstalled", "Atoll {0} was not installed. What happened is in update.log in the logs folder.", failed));
            _ = OfferUpdateAsync("update-failed", Updater.Error!, L.T("updates.open", "Update…"), OpenUpdates);
        }

        if (!_settings.CheckForUpdates
            || _settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < UpdateCheck.Interval)
        {
            return;
        }

        _ = CheckForUpdatesAsync(TimeSpan.FromSeconds(WindowLink.Plan.IsFirst ? 10 : 40), fromUser: false);
    }

    /// <param name="fromUser">From "About", where the answer is shown; otherwise a strip offers a newer version.</param>
    private async Task CheckForUpdatesAsync(TimeSpan delay, bool fromUser)
    {
        await Task.Delay(delay);
        if (!fromUser && _settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < UpdateCheck.Interval)
        {
            return; // another window has asked meanwhile
        }

        if (!await Updater.CheckAsync(CancellationToken.None))
        {
            return;
        }

        _settings.LastUpdateCheckUtc = DateTime.UtcNow;
        SettingsStore.Save(_settings);
        if (fromUser || Updater is not { Stage: UpdateStage.Available, Update: { } update } || update.Version == _settings.SkippedVersion)
        {
            return;
        }

        var answer = await ShowBanner("update",
            L.T("updates.available", "Atoll {0} is out (you have {1}).", update.Version, AppVersion),
            new[] { L.T("updates.open", "Update…"), L.T("updates.notNow", "Not Now"), L.T("updates.skip", "Skip This Version") });
        switch (answer)
        {
            case 0:
                OpenUpdates();
                break;
            case 2:
                _settings.SkippedVersion = update.Version;
                SettingsStore.Save(_settings);
                break;
        }
    }

    private void OpenUpdates() => OpenSettings(AboutSection);

    private async Task OfferUpdateAsync(string id, string text, string button, Action action)
    {
        if (await ShowBanner(id, text, new[] { button, L.T("updates.notNow", "Not Now") }) == 0)
        {
            action();
        }
    }

    /// <summary>Downloads the newer version; the user goes on working and is told when it is ready.</summary>
    private async Task DownloadUpdateAsync()
    {
        await Updater.DownloadAsync();
        if (_active is { Kind: TabKind.Settings } && _settingsView?.Current == AboutSection)
        {
            return; // the page shows it
        }

        if (Updater is { Stage: UpdateStage.Ready, Setup: { } setup })
        {
            await OfferUpdateAsync("update", L.T("updates.ready", "Atoll {0} is ready to install", setup.Version), L.T("updates.install", "Restart and Update"), InstallUpdate);
        }
        else if (Updater.Error is { } error)
        {
            StatusText.Text = L.T("updates.downloadFailed", "Could not download the update: {0}", error);
        }
    }

    /// <summary>Closes all windows as usual (unsaved files are asked about, the sessions are saved); the installer runs after that.</summary>
    private void InstallUpdate()
    {
        if (Updater.Setup is { } setup)
        {
            _ = CloseAllWindowsAsync(() => Program.SetupToRun = setup);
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
