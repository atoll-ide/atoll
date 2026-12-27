using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Toolchain;
using Atoll.Languages.Lsp;
using Atoll.Core.Localization;
using Atoll.Core.Settings;

namespace Atoll.Languages.Tools;

/// <summary>
/// Installs a plugin's tool (<see cref="ToolDefinition"/>) into the IDE's store: downloads the archive for
/// this machine, checks its SHA-256, unpacks it into tools\&lt;id&gt;@&lt;version&gt; and writes the stamp last,
/// so a broken download never counts as installed. Afterwards <see cref="ToolEnvironment.Apply"/> is
/// called with the store's tools, and processes started from then on see the tool.
/// Installing is started only by the user.
/// </summary>
public sealed class ToolInstaller
{
    private readonly ToolStore _store;
    private readonly HttpClient _http;

    public ToolInstaller(ToolStore store, HttpClient? http = null)
    {
        _store = store;
        _http = http ?? VerifiedDownload.Http;
    }

    public ToolStore Store => _store;

    /// <summary>
    /// For a tool with a release channel (<see cref="ToolDefinition.Releases"/>): the description of the
    /// newest release, with its version and the checked file for this machine. A fixed tool comes back as it is.
    /// </summary>
    public async Task<(ToolDefinition? Definition, string? Error)> ResolveAsync(ToolDefinition definition, CancellationToken cancellationToken)
    {
        if (definition.Releases is not { IsValid: true } releases || definition.ForThisMachine() is not null)
        {
            return (definition, null);
        }

        try
        {
            if (releases.Kind == "python")
            {
                var (python, pythonSize) = await PythonReleases.FindLatestAsync(_http, releases.Channel, cancellationToken);
                return (definition.WithRelease(python.Version, new Atoll.Core.Languages.ArchiveDownload { Url = python.Url, Sha256 = python.Sha256, Size = pythonSize }), null);
            }

            var (release, size) = await DotnetReleases.FindLatestAsync(_http, releases.Channel, cancellationToken);
            return (definition.WithRelease(release.Version, new Atoll.Core.Languages.ArchiveDownload { Url = release.Url, Sha256 = release.Sha512, Size = size }), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or PlatformNotSupportedException)
        {
            return (null, L.T("tool.latestFailed", "could not find the latest version of {0}: {1}", definition.Name, ex.Message));
        }
    }

    /// <summary>Installs the tool; returns null on success, or the error text.</summary>
    /// <param name="progress">Bytes downloaded so far.</param>
    public async Task<string?> InstallAsync(ToolDefinition definition, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (!definition.IsValid)
        {
            return L.T("tool.badDefinition", "the program's description has an error");
        }

        // Two windows may want the same program at once: the second waits and finds it installed.
        using var turn = await SharedLock.WaitForFileAsync(_store.FolderOf(definition) + ".lock", cancellationToken);
        if (_store.IsInstalled(definition))
        {
            return null;
        }

        if (definition.ForThisMachine() is not { } download)
        {
            return L.T("tool.noPlatform", "{0} is not released for this system", definition.Name);
        }

        var folder = _store.FolderOf(definition);
        var file = folder + ".download";
        var existedBefore = Directory.Exists(folder);
        var done = false;
        try
        {
            Directory.CreateDirectory(_store.Folder);
            if (await VerifiedDownload.DownloadAsync(_http, download.Url, download.Sha256, file, cancellationToken, progress) is { } error)
            {
                return error;
            }

            var kind = VerifiedDownload.KindOf(download.Url);
            var programName = Path.GetFileName(definition.Executable.Replace('/', Path.DirectorySeparatorChar));
            await Task.Run(() => VerifiedDownload.Unpack(file, kind, folder, programName, definition.Exclude), cancellationToken);

            if (!File.Exists(Path.Combine(folder, definition.Executable)))
            {
                return L.T("tool.notInArchive", "the archive has no {0}", definition.Executable);
            }

            long before = 0;
            foreach (var part in definition.Parts)
            {
                var offset = before;
                // Passed on at once: a Progress<long> here would post each report to the thread pool, out of order and
                // sometimes after the install returned (the caller's own Progress already moves it to the UI thread).
                var partProgress = progress is null ? null : new ShiftedProgress(progress, download.Size + offset);
                if (await VerifiedDownload.DownloadAsync(_http, part.Url, part.Sha256, file, cancellationToken, partProgress) is { } partError)
                {
                    return partError;
                }

                var partFolder = Path.Combine(folder, part.Path.Replace('/', Path.DirectorySeparatorChar));
                await Task.Run(() => VerifiedDownload.Unpack(file, VerifiedDownload.KindOf(part.Url), partFolder, Path.GetFileName(new Uri(part.Url).AbsolutePath)), cancellationToken);
                File.Delete(file);
                before += part.Size;
            }

            WriteExtras(definition, folder);
            _store.WriteStamp(definition);
            done = true;
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }

            // A half-unpacked folder (no stamp: never complete) must not stay behind taking hundreds of MB.
            if (!done && !existedBefore && Directory.Exists(folder) && !File.Exists(Path.Combine(folder, ToolStore.StampFile)))
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>The plugin's files (only when missing: the user may have changed php.ini) and the start scripts.</summary>
    private static void WriteExtras(ToolDefinition definition, string folder)
    {
        var root = Path.GetFullPath(folder);
        foreach (var extra in definition.Files)
        {
            var path = Path.GetFullPath(Path.Combine(root, extra.Path));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || File.Exists(path))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Join(Environment.NewLine, extra.Lines.Select(l => ToolDefinition.Expand(l, root))) + Environment.NewLine);
        }

        foreach (var launcher in definition.Launchers)
        {
            File.WriteAllText(Path.Combine(root, launcher.Name + ".cmd"), ToolDefinition.CmdLauncher(launcher, root));
            File.WriteAllText(Path.Combine(root, launcher.Name), ToolDefinition.ShLauncher(launcher, root));
        }
    }

    /// <summary>
    /// Starts the installed program with its version arguments (only a real .exe: a .phar runs through
    /// its launcher). Returns null when it answers, else what to tell the user — usually a missing
    /// runtime library, which the plugin's notice names.
    /// </summary>
    public async Task<string?> VerifyAsync(ToolDefinition definition, CancellationToken cancellationToken)
    {
        var program = Path.Combine(_store.FolderOf(definition), definition.Executable.Replace('/', Path.DirectorySeparatorChar));
        if (!program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var output = await ToolchainLookup.System.Run(program, definition.VersionArgs, TimeSpan.FromSeconds(10), cancellationToken);
        if (output is { ExitCode: 0 })
        {
            return null;
        }

        var reason = output is null ? L.T("tool.didNotStart", "did not start") : L.T("tool.exitCode", "exited with code 0x{0:X8}", output.ExitCode);
        return L.T("tool.installedBut", "{0} is installed, but {1}", definition.Name, reason) + (definition.Notice is { Length: > 0 } notice ? ". " + notice : "");
    }

    private sealed class ShiftedProgress(IProgress<long> inner, long shift) : IProgress<long>
    {
        public void Report(long value) => inner.Report(shift + value);
    }
}
