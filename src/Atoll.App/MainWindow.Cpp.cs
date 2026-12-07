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
            CppCompilers.Msvc => "C++ по умолчанию: компилятор Microsoft (MSVC)",
            CppCompilers.Free => "C++ по умолчанию: свободный компилятор (LLVM/Clang + MinGW)",
            _ => "C++ по умолчанию: свободный, если установлен, иначе MSVC",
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

        var answer = await new ConfirmDialog("Компилятор Microsoft (MSVC)",
                "IDE скачает официальный установщик Build Tools for Visual Studio (около 6 МБ, aka.ms) и откроет его " +
                "с отмеченной нагрузкой «Разработка классических приложений на C++». Дальше — окно Microsoft: " +
                "условия, права администратора и кнопка «Установить». На диске займёт несколько гигабайт — " +
                "точный размер покажет установщик.\n\n" +
                "Пользоваться Build Tools можно при действующей лицензии Visual Studio. Community бесплатна для частных " +
                "лиц, открытых проектов и организаций до 5 человек (кроме крупных компаний). Условия — ссылки на странице «Инструменты».",
                "Продолжить", null)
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
            StatusText.Text = "Скачиваю установщик Build Tools с aka.ms…";
            try
            {
                await using var download = await Atoll.Languages.Lsp.VerifiedDownload.Http.GetStreamAsync(MsvcSetup.BootstrapperUrl);
                await using var file = File.Create(bootstrapper);
                await download.CopyToAsync(file);
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or TaskCanceledException)
            {
                StatusText.Text = "Компилятор Microsoft: не удалось скачать установщик: " + ex.Message;
                return;
            }

            // Microsoft publishes no checksum for the bootstrapper: its Authenticode signature is checked instead.
            if (Authenticode.Check(bootstrapper, "Microsoft Corporation") is { } problem)
            {
                StatusText.Text = "Компилятор Microsoft: установщик не прошёл проверку — " + problem + ". Он не запущен.";
                return;
            }

            StatusText.Text = "Компилятор Microsoft: открыт установщик Microsoft — подтвердите права администратора и нажмите «Установить»…";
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
                    StatusText.Text = "Компилятор Microsoft: установщик не запустился";
                    return;
                }

                await process.WaitForExitAsync();
                exitCode = process.ExitCode;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                StatusText.Text = "Компилятор Microsoft: права администратора не даны, установка не начата";
                return;
            }

            var (success, text) = MsvcSetup.Describe(exitCode);
            StatusText.Text = "Компилятор Microsoft: " + text;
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
