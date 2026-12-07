using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Settings;
using Atoll.Core.Toolchain;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// C++ compilers: the default one (the free llvm-mingw, or MSVC), and installing MSVC with Microsoft's
/// own installer. The IDE downloads Microsoft's Build Tools bootstrapper, checks its signature and opens
/// it with the C++ workload selected; the user reads Microsoft's terms and presses "Install" there.
/// </summary>
public partial class MainWindow
{
    private bool _msvcInstalling;

    private bool IsMsvcInstalling() => _msvcInstalling;

    /// <summary>The user's choice of the default C++ compiler (null: automatic).</summary>
    private string? CppCompilerChoice() => _settings.CppCompiler;

    private void SetCppCompilerChoice(string? choice)
    {
        _settings.CppCompiler = choice;
        SettingsStore.Save(_settings);
        StatusText.Text = choice switch
        {
            CppCompilers.Msvc => L.T("cpp.default.msvc", "Default C++: the Microsoft compiler (MSVC)"),
            CppCompilers.Free => L.T("cpp.default.free", "Default C++: the free compiler (LLVM/Clang + MinGW)"),
            _ => L.T("cpp.default.auto", "Default C++: the free one if installed, otherwise MSVC"),
        };
        ToolsChanged?.Invoke();
    }

    /// <summary>The "Установить компилятор Microsoft…" button: asks, downloads, checks, opens Microsoft's installer, waits.</summary>
    private async Task InstallMsvcAsync()
    {
        if (_msvcInstalling)
        {
            return;
        }

        var answer = await new ConfirmDialog(L.T("cpp.msvc.title", "Microsoft Compiler (MSVC)"),
                L.T("cpp.msvc.confirm.1", "The IDE will download the official Build Tools for Visual Studio installer (about 6 MB, aka.ms) and open it") +
                L.T("cpp.msvc.confirm.2", "with the “Desktop development with C++” workload checked. Then it is Microsoft's window:") +
                L.T("cpp.msvc.confirm.3", "the terms, administrator rights and the “Install” button. It takes several gigabytes of disk —") +
                L.T("cpp.msvc.confirm.4", "the installer shows the exact size.\n\n") +
                L.T("cpp.msvc.confirm.5", "Build Tools may be used with a valid Visual Studio license. Community is free for individuals,") +
                L.T("cpp.msvc.confirm.6", "open-source projects and organizations of up to 5 people (except large companies). The terms are linked on the Tools page."),
                L.T("cpp.msvc.continue", "Continue"), null)
            .ShowDialog<ConfirmResult>(this);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        _msvcInstalling = true;
        ToolsChanged?.Invoke();
        var bootstrapper = Path.Combine(Path.GetTempPath(), $"atoll-vs_buildtools-{Environment.ProcessId}.exe");
        try
        {
            StatusText.Text = L.T("cpp.msvc.downloading", "Downloading the Build Tools installer from aka.ms…");
            try
            {
                await using var download = await Atoll.Languages.Lsp.VerifiedDownload.Http.GetStreamAsync(MsvcSetup.BootstrapperUrl);
                await using var file = File.Create(bootstrapper);
                await download.CopyToAsync(file);
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or TaskCanceledException)
            {
                StatusText.Text = L.T("cpp.msvc.downloadFailed", "Microsoft compiler: could not download the installer:") + ex.Message;
                return;
            }

            // Microsoft publishes no checksum for the bootstrapper: its Authenticode signature is checked instead.
            if (Authenticode.Check(bootstrapper, "Microsoft Corporation") is { } problem)
            {
                StatusText.Text = L.T("cpp.msvc.notVerified", "Microsoft compiler: the installer failed verification —") + problem + L.T("cpp.msvc.notStarted", ". It was not started.");
                return;
            }

            StatusText.Text = L.T("cpp.msvc.opened", "Microsoft compiler: the Microsoft installer is open — confirm administrator rights and click “Install”…");
            var info = new ProcessStartInfo(bootstrapper)
            {
                Arguments = string.Join(" ", MsvcSetup.Arguments(RuntimeInformation.OSArchitecture)),
                UseShellExecute = true, // the installer asks for administrator rights (UAC)
            };

            int exitCode;
            try
            {
                using var process = Process.Start(info);
                if (process is null)
                {
                    StatusText.Text = L.T("cpp.msvc.didNotStart", "Microsoft compiler: the installer did not start");
                    return;
                }

                await process.WaitForExitAsync();
                exitCode = process.ExitCode;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                StatusText.Text = L.T("cpp.msvc.noAdmin", "Microsoft compiler: administrator rights were not given, the installation did not start");
                return;
            }

            var (success, text) = MsvcSetup.Describe(exitCode);
            StatusText.Text = L.T("cpp.msvc.prefix", "Microsoft compiler:") + text;
            if (success)
            {
                _toolchain = null; // the next search finds the new Build Tools
            }
        }
        finally
        {
            _msvcInstalling = false;
            try { File.Delete(bootstrapper); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            ToolsChanged?.Invoke();
            if (_toolsPage is { } page)
            {
                _ = page.LoadAsync(force: true);
            }
        }
    }
}
