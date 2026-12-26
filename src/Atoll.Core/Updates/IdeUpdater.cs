using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Localization;
using Atoll.Core.Plugins;

namespace Atoll.Core.Updates;

public enum UpdateStage
{
    /// <summary>Not asked yet.</summary>
    None,
    Checking,

    /// <summary>The running version is the newest.</summary>
    Latest,

    /// <summary>There is a newer one.</summary>
    Available,
    Downloading,

    /// <summary>Downloaded and checked: installed when the IDE restarts.</summary>
    Ready,
}

/// <summary>An installer that was checked: the file and the SHA-256 it must still have when it is started.</summary>
public sealed record VerifiedSetup(string Path, string Sha256, string Version);

/// <summary>
/// The update of the IDE itself, step by step and only as the user asks: look for a newer version, download its
/// installer, check it. A checksum from the same place as the file proves little, so the list of checksums must be
/// signed with the key of the plugin catalog (<see cref="CatalogSignature"/>), which is not on GitHub. The installer
/// names its version and the list names the installer, so an old signed release cannot pass for a new one.
/// </summary>
public sealed class IdeUpdater
{
    public const string ChecksumsFile = "SHA256SUMS.txt";

    /// <summary>The list of checksums and its signature are small.</summary>
    private const int MaxListBytes = 64 * 1024;

    private readonly string _currentVersion;
    private readonly string? _architecture;
    private readonly string _folder;
    private readonly IReadOnlyList<string> _trustedKeys;
    private readonly Func<CancellationToken, Task<AvailableUpdate?>> _find;
    private readonly Func<string, CancellationToken, Task<Stream>> _open;
    private CancellationTokenSource? _download;

    /// <param name="architecture">"x64" or "arm64"; null when this copy was not installed by the installer.</param>
    /// <param name="folder">Where installers are downloaded to.</param>
    /// <param name="open">Opens a download.</param>
    public IdeUpdater(string currentVersion, string? architecture, string folder, IReadOnlyList<string> trustedKeys,
        Func<CancellationToken, Task<AvailableUpdate?>> find, Func<string, CancellationToken, Task<Stream>> open)
    {
        _currentVersion = currentVersion;
        _architecture = architecture;
        _folder = folder;
        _trustedKeys = trustedKeys;
        _find = find;
        _open = open;
    }

    /// <summary>The stage, the progress or the error changed. Comes on the thread that called.</summary>
    public event Action? Changed;

    public UpdateStage Stage { get; private set; }

    public AvailableUpdate? Update { get; private set; }

    /// <summary>What went wrong with the last step; null when nothing did.</summary>
    public string? Error { get; private set; }

    public long Received { get; private set; }

    public VerifiedSetup? Setup { get; private set; }

    /// <summary>The installer for this computer in the newer release, if the IDE may install it.</summary>
    public ReleaseFile? Installer =>
        Update is { } update && _architecture is not null
        && update.Files.ContainsKey(ChecksumsFile) && update.Files.ContainsKey(ChecksumsFile + CatalogSignature.Suffix)
            ? update.Files.GetValueOrDefault(SetupName(update.Version, _architecture))
            : null;

    public static string SetupName(string version, string architecture) => $"Atoll-{version}-Setup-{architecture}.exe";

    /// <summary>Asks for a newer version. While one is being downloaded or waits for the restart, does nothing.</summary>
    /// <returns>False when it could not be found out (<see cref="Error"/>).</returns>
    public async Task<bool> CheckAsync(CancellationToken cancel)
    {
        if (Stage is UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Ready)
        {
            return true;
        }

        var before = Stage;
        Move(UpdateStage.Checking);
        try
        {
            Update = await _find(cancel);
            Move(Update is null ? UpdateStage.Latest : UpdateStage.Available);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            Move(before, e.Message);
            return false;
        }
    }

    /// <summary>Downloads the installer and checks it; <see cref="UpdateStage.Ready"/> only when everything matches.</summary>
    public async Task DownloadAsync()
    {
        if (Stage != UpdateStage.Available || Update is not { } update || Installer is not { } installer)
        {
            return;
        }

        using var cancel = _download = new CancellationTokenSource();
        Received = 0;
        Move(UpdateStage.Downloading);
        var name = SetupName(update.Version, _architecture!);
        var path = Path.Combine(_folder, name);
        try
        {
            var expected = await ChecksumOfAsync(update, name, cancel.Token);
            var progress = new Progress<long>(received =>
            {
                if (Stage == UpdateStage.Downloading)
                {
                    Received = received;
                    Changed?.Invoke();
                }
            });
            // Tens of megabytes to receive and to hash: not on the thread of the window.
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(_folder);
                if (!File.Exists(path) || await HashAsync(path, cancel.Token) != expected)
                {
                    await FetchAsync(installer, path, expected, progress, cancel.Token);
                }
            }, cancel.Token);

            Setup = new VerifiedSetup(path, expected, update.Version);
            Move(UpdateStage.Ready);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Move(UpdateStage.Available);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Move(UpdateStage.Available, e.Message);
        }
        finally
        {
            _download = null;
        }
    }

    public void CancelDownload() => _download?.Cancel();

    /// <summary>Says why the last installation did not happen (<see cref="FinishPrevious"/>).</summary>
    public void Report(string error) => Move(Stage, error);

    private async Task<string> ChecksumOfAsync(AvailableUpdate update, string name, CancellationToken cancel)
    {
        var list = await ReadSmallAsync(update.Files[ChecksumsFile].Url, cancel);
        var signature = await ReadSmallAsync(update.Files[ChecksumsFile + CatalogSignature.Suffix].Url, cancel);
        return Checksum(list, Encoding.UTF8.GetString(signature), _trustedKeys, name)
               ?? throw new InvalidDataException(L.T("updates.notSigned", "the update is not signed by Atoll, so it was not installed"));
    }

    /// <summary>The checksum of a file from the signed list; null when the signature is wrong or the file is not in the list.</summary>
    public static string? Checksum(byte[] list, string signature, IReadOnlyList<string> trustedKeys, string name)
    {
        if (CatalogSignature.Verify(list, signature, trustedKeys) is not null)
        {
            return null;
        }

        // "<64 hex characters>  <name>", as sha256sum writes it.
        return Encoding.UTF8.GetString(list).ReplaceLineEndings("\n").Split('\n')
            .Where(line => line.Length > 66 && line[64..66] == "  " && line[66..] == name && line[..64].All(char.IsAsciiHexDigit))
            .Select(line => line[..64].ToLowerInvariant())
            .FirstOrDefault();
    }

    private async Task<byte[]> ReadSmallAsync(string url, CancellationToken cancel)
    {
        await using var stream = await _open(url, cancel);
        var buffer = new byte[MaxListBytes + 1];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancel);
        return read <= MaxListBytes ? buffer[..read] : throw new InvalidDataException(L.T("updates.notSigned", "the update is not signed by Atoll, so it was not installed"));
    }

    private async Task FetchAsync(ReleaseFile installer, string path, string expected, IProgress<long> progress, CancellationToken cancel)
    {
        var part = path + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var stream = await _open(installer.Url, cancel))
            await using (var file = File.Create(part))
            {
                var buffer = new byte[81920];
                int read;
                long received = 0, reported = 0;
                while ((read = await stream.ReadAsync(buffer, cancel)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                    hash.AppendData(buffer, 0, read);
                    received += read;
                    if (received > installer.Size)
                    {
                        break; // not the file that was announced; the checksum refuses it below
                    }

                    if (received - reported >= 256 * 1024)
                    {
                        reported = received;
                        progress.Report(received);
                    }
                }
            }

            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != expected)
            {
                throw new InvalidDataException(L.T("updates.damaged", "the download is damaged or was replaced: the checksum does not match"));
            }

            File.Move(part, path, overwrite: true);
        }
        finally
        {
            Delete(part);
        }
    }

    private void Move(UpdateStage stage, string? error = null)
    {
        Stage = stage;
        Error = error;
        Changed?.Invoke();
    }

    // ---------- Starting the installer, and the start after it ----------

    /// <summary>
    /// Opens the installer for reading if it still is the file that was checked: while the stream is open, nobody can
    /// replace the file. Null when it is not.
    /// </summary>
    public static FileStream? OpenChecked(VerifiedSetup setup)
    {
        FileStream? file = null;
        try
        {
            file = new FileStream(setup.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexStringLower(SHA256.HashData(file)) == setup.Sha256)
            {
                return file;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Gone or in use: not started.
        }

        file?.Dispose();
        return null;
    }

    /// <summary>Notes that the installer of a version is about to run; <see cref="FinishPrevious"/> looks at how it went.</summary>
    public static void MarkStarted(string folder, string version) => File.WriteAllText(MarkOf(folder), version);

    /// <summary>
    /// At the start of the IDE: removes installers that are not needed any more. Returns the version whose installation
    /// was started and did not happen (stopped, failed), or null.
    /// </summary>
    public static string? FinishPrevious(string folder, string currentVersion)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        string? failed = null;
        try
        {
            var mark = MarkOf(folder);
            if (File.Exists(mark))
            {
                var version = File.ReadAllText(mark).Trim();
                failed = PluginCatalog.CompareVersions(version, currentVersion) > 0 ? version : null;
                File.Delete(mark);
            }

            foreach (var file in Directory.GetFiles(folder, "Atoll-*-Setup-*.exe*"))
            {
                // A newer one was downloaded but not installed yet: kept, it is checked again before it is used.
                var version = Path.GetFileName(file)["Atoll-".Length..].Split("-Setup-")[0];
                if (file.EndsWith(".part", StringComparison.Ordinal) || PluginCatalog.CompareVersions(version, currentVersion) <= 0)
                {
                    Delete(file);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Next time.
        }

        return failed;
    }

    private static string MarkOf(string folder) => Path.Combine(folder, "started.txt");

    private static async Task<string> HashAsync(string path, CancellationToken cancel)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancel));
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still in use (the installer that has just started this IDE): the next start removes it.
        }
    }
}
