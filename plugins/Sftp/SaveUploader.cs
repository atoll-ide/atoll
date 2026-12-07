using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using SftpPlugin.Core;
using SftpPlugin.Transport;
using Atoll.Core.Localization;

namespace SftpPlugin;

/// <summary>
/// Sends files to the server when they are saved, for profiles with «Отправлять при сохранении».
/// Saves within a short moment are sent together; one upload runs at a time; the connection stays open
/// for a minute after the last one. A file the server changed is not sent — the status line says so.
/// </summary>
internal sealed class SaveUploader : IAsyncDisposable
{
    /// <summary>"Save all" and format-on-save come as several events: wait this long for the rest.</summary>
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan KeepConnection = TimeSpan.FromSeconds(60);

    private readonly SyncPluginEntry _plugin;
    private readonly object _gate = new();
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Signature, ReusableConnector Connector)> _connectors = new();

    /// <summary>Profiles whose password prompt was cancelled: not asked again until the IDE restarts.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _off = new();

    private readonly CancellationTokenSource _stop = new();
    private bool _running;
    private int _generation;

    public SaveUploader(SyncPluginEntry plugin) => _plugin = plugin;

    public void ProfileChanged(SyncProfile profile) => _off.TryRemove(profile.Id, out _);

    public void OnFileSaved(string path)
    {
        if (!Targets(path).Any())
        {
            return;
        }

        int generation;
        lock (_gate)
        {
            _pending.Add(path);
            generation = ++_generation;
        }

        _ = Task.Delay(Gather, _stop.Token).ContinueWith(_ => StartIfQuiet(generation), TaskScheduler.Default);
    }

    /// <summary>Profiles that want this file on save.</summary>
    private IEnumerable<SyncProfile> Targets(string path) =>
        _plugin.Store.Profiles.Where(p => p.UploadOnSave && !_off.ContainsKey(p.Id) && SyncProfileStore.IsInside(path, p.LocalRoot));

    private void StartIfQuiet(int generation)
    {
        lock (_gate)
        {
            if (generation != _generation || _running || _stop.IsCancellationRequested)
            {
                return;
            }

            _running = true;
        }

        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                List<string> files;
                lock (_gate)
                {
                    if (_pending.Count == 0 || _stop.IsCancellationRequested)
                    {
                        _running = false;
                        return;
                    }

                    files = _pending.ToList();
                    _pending.Clear();
                }

                var profiles = files.SelectMany(Targets).Distinct().ToList();
                foreach (var profile in profiles)
                {
                    await UploadAsync(profile, files).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _running = false;
            }

            Status(L.T("sftp.save.error", "Upload on save: {0}", ex.Message));
        }
    }

    private async Task UploadAsync(SyncProfile profile, List<string> files)
    {
        var watch = Stopwatch.StartNew();
        var connector = ConnectorFor(profile);
        SaveUploadResult? result;
        try
        {
            result = await _plugin.Login.RunAsync(profile, () => _plugin.Service.UploadSavedAsync(profile, files, connector, _stop.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            // The password or trust question was cancelled: do not ask on every save.
            _off[profile.Id] = true;
            Status(L.T("sftp.save.off", "Upload to “{0}” on save is off until the IDE restarts (the sign-in was cancelled). Server → Upload — by hand.", profile.Name));
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Status(L.T("sftp.save.notSent", "Not uploaded to “{0}”: {1}", profile.Name, ex.Message));
            return;
        }

        if (result is not null)
        {
            Status(Describe(profile, result, watch.Elapsed));
        }
    }

    internal static string? Describe(SyncProfile profile, SaveUploadResult result, TimeSpan elapsed)
    {
        static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

        if (result.Conflicts.Count > 0)
        {
            var first = result.Conflicts[0];
            var more = result.Conflicts.Count > 1 ? L.T("sftp.save.more", " (and {0} more)", result.Conflicts.Count - 1) : "";
            return L.T("sftp.save.conflict", "{0}{1} was not uploaded to “{2}”: {3}. Server → Compare to decide.", Name(first.Path), more, profile.Name, SyncService.ConflictReason(first));
        }

        if (result.Failed.Count > 0)
        {
            var first = result.Failed[0];
            return L.T("sftp.save.failed", "Not uploaded to “{0}”: {1} — {2}", profile.Name, Name(first.Action.Path), first.Reason);
        }

        if (result.Uploaded.Count > 0)
        {
            var what = result.Uploaded.Count == 1 ? Name(result.Uploaded[0]) : L.T("sftp.save.files", "files: {0}", result.Uploaded.Count);
            var time = elapsed.TotalSeconds < 1 ? L.T("sftp.save.ms", "{0:0} ms", elapsed.TotalMilliseconds) : L.T("sftp.save.s", "{0:0.0} s", elapsed.TotalSeconds);
            return L.T("sftp.save.done", "↑ Uploaded to “{0}”: {1} ({2})", profile.Name, what, time);
        }

        return result.Same.Count > 0 ? L.T("sftp.save.same", "{0} is already the same on “{1}”", Name(result.Same[0]), profile.Name) : null;
    }

    /// <summary>One kept connection per profile; a new one when the profile's server settings change.</summary>
    private ReusableConnector ConnectorFor(SyncProfile profile)
    {
        var signature = $"{profile.ServerKey}|{profile.User}|{profile.Auth}|{profile.KeyFile}|{profile.RemoteRoot}";
        lock (_gate)
        {
            if (_connectors.TryGetValue(profile.Id, out var known) && known.Signature == signature)
            {
                return known.Connector;
            }

            if (known.Connector is not null)
            {
                _ = known.Connector.DisposeAsync().AsTask();
            }

            var connector = new ReusableConnector(RemoteConnectors.For(profile, _plugin.KnownHosts, _plugin.Secrets), KeepConnection);
            _connectors[profile.Id] = (signature, connector);
            return connector;
        }
    }

    private void Status(string? text)
    {
        if (text is not null)
        {
            Dispatcher.UIThread.Post(() => _plugin.HostOrNull?.SetStatus(text));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        List<ReusableConnector> connectors;
        lock (_gate)
        {
            connectors = _connectors.Values.Select(c => c.Connector).ToList();
            _connectors.Clear();
        }

        foreach (var connector in connectors)
        {
            await connector.DisposeAsync().ConfigureAwait(false);
        }
    }
}
