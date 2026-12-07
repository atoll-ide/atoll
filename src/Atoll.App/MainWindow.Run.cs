using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Atoll.App.Terminals;
using Atoll.App.UI;
using Atoll.Core.Languages;
using Atoll.Core.Running;
using Atoll.Core.Terminal;
using Atoll.Core.Toolchain;
using Atoll.Sdk.UI;

namespace Atoll.App;

/// <summary>
/// ▶ in the top bar: runs the current file by its language's runner or a configuration of the project's
/// .ide/run.json. The steps go into a temporary .cmd script that runs in its own terminal tab ("▶ name"),
/// so the program can read the keyboard and sees the IDE's tools; F5 runs, Shift+F5 stops.
/// </summary>
public partial class MainWindow
{
    private const string RunProfileId = "run";

    /// <summary>The configuration ▶ runs, or null for the current file.</summary>
    private string? _runTarget;

    private TerminalSession? _runSession;
    private string? _runScript;
    private string? _runFolder;
    private readonly Stopwatch _runClock = new();

    /// <summary>Places in source files the last run printed (compiler errors, tracebacks); F8 goes through them.</summary>
    private System.Collections.Generic.List<OutputLocation> _runLocations = new();
    private int _runLocationIndex = -1;

    private bool IsRunning => _runSession is { HasExited: false };

    private void InitRun()
    {
        UpdateRunButton();
        Command("run.start", "Запустить", "F5", () => _ = StartRunAsync());
        Command("run.stop", "Остановить запуск", "Shift+F5", StopRun, when: () => IsRunning);
        Command("run.configure", "Изменить конфигурации запуска (.ide/run.json)", null, () => _ = EditRunConfigurationsAsync());
        Command("run.nextLocation", "К следующей ошибке из вывода запуска", "F8", () => _ = GoToRunLocationAsync(+1), when: () => _runLocations.Count > 0);
        Command("run.previousLocation", "К предыдущей ошибке из вывода запуска", "Shift+F8", () => _ = GoToRunLocationAsync(-1), when: () => _runLocations.Count > 0);
    }

    /// <summary>Opens the next (or previous) place the last run printed, going round; the status bar shows its message.</summary>
    private async Task GoToRunLocationAsync(int direction)
    {
        if (_runLocations.Count == 0)
        {
            return;
        }

        _runLocationIndex = ((_runLocationIndex + direction) % _runLocations.Count + _runLocations.Count) % _runLocations.Count;
        var location = _runLocations[_runLocationIndex];
        var column = Math.Max(0, location.Column - 1);
        await NavigateToAsync(new Atoll.Sdk.SourceLocation(location.Path, location.Line - 1, column, location.Line - 1, column));
        StatusText.Text = $"{_runLocationIndex + 1} из {_runLocations.Count} · {location}"
                          + (location.Message.Length > 0 ? $" · {location.Severity}: {location.Message}" : "")
                          + " · F8 / Shift+F8 — дальше / назад";
    }

    private void OnRunClick(object? sender, RoutedEventArgs e)
    {
        if (IsRunning)
        {
            StopRun();
        }
        else
        {
            _ = StartRunAsync();
        }
    }

    private void UpdateRunButton()
    {
        RunButton.Content = IconView.Create(IsRunning ? Icons.Stop : Icons.Play, 17);
        ToolTip.SetTip(RunButton, IsRunning ? "Остановить (Shift+F5)" : "Запустить (F5)");
        Avalonia.Automation.AutomationProperties.SetName(RunButton, IsRunning ? "Остановить" : "Запустить");
        RunTargetText.Text = _runTarget ?? "Текущий файл";
    }

    /// <summary>The list under the ▾: the current file, the project's configurations, editing them, stopping.</summary>
    private void OnRunTargetClick(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
        var file = _active?.FilePath;
        var current = new MenuItem
        {
            Header = file is null ? "Текущий файл" : $"Текущий файл · {Path.GetFileName(file)}",
            Icon = _runTarget is null ? new TextBlock { Text = "✓" } : null,
        };
        current.Click += (_, _) => SelectRunTarget(null);
        menu.Items.Add(current);

        if (_tree.RootPath is { } root)
        {
            try
            {
                var configurations = RunPlanner.Merge(ProjectConfigurations.Detect(root, compiler: null), RunPlanner.Load(root)).Configurations;
                if (configurations.Count > 0)
                {
                    menu.Items.Add(new Separator());
                }

                foreach (var configuration in configurations)
                {
                    var name = configuration.Name;
                    var item = new MenuItem
                    {
                        Header = name,
                        Icon = string.Equals(_runTarget, name, StringComparison.OrdinalIgnoreCase) ? new TextBlock { Text = "✓" } : null,
                    };
                    item.Click += (_, _) => SelectRunTarget(name);
                    menu.Items.Add(item);
                }
            }
            catch (RunException ex)
            {
                menu.Items.Add(new MenuItem { Header = "Ошибка в .ide/run.json: " + ex.Message, IsEnabled = false });
            }
        }

        menu.Items.Add(new Separator());
        var edit = new MenuItem { Header = "Изменить конфигурации…", IsEnabled = _tree.RootPath is not null };
        ToolTip.SetTip(edit, _tree.RootPath is null ? "Конфигурации хранятся в папке проекта — откройте папку" : ".ide/run.json в папке проекта");
        edit.Click += (_, _) => _ = EditRunConfigurationsAsync();
        menu.Items.Add(edit);
        if (IsRunning)
        {
            var stop = new MenuItem { Header = "Остановить", InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.F5, Avalonia.Input.KeyModifiers.Shift) };
            stop.Click += (_, _) => StopRun();
            menu.Items.Add(stop);
        }

        menu.ShowAt(RunTargetButton);
    }

    private void SelectRunTarget(string? configuration)
    {
        _runTarget = configuration;
        UpdateRunButton();
    }

    /// <summary>Opens .ide/run.json of the project, creating it with an example first.</summary>
    private async Task EditRunConfigurationsAsync()
    {
        if (_tree.RootPath is not { } root)
        {
            StatusText.Text = "Конфигурации запуска хранятся в папке проекта: откройте папку (Ctrl+O)";
            return;
        }

        var path = RunPlanner.RunFilePath(root);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, RunPlanner.Template(_active?.FilePath), new UTF8Encoding(false));
        }

        await OpenFileAsync(path, activate: true);
    }

    /// <summary>F5 / ▶: what is selected, saved first, in its own terminal tab.</summary>
    private async Task StartRunAsync()
    {
        // A run executes the project's own configurations and build: only in a trusted folder (S3).
        if (TrustTarget() is { } folder && !_settings.IsTrusted(folder))
        {
            StatusText.Text = "Запуск выключен в ограниченном режиме: сначала доверьте папку";
            await AskTrustAsync();
            if (!_settings.IsTrusted(folder))
            {
                return;
            }
        }

        RunPlan plan;
        try
        {
            if (await PlanRunAsync() is not { } planned)
            {
                return;
            }

            plan = planned;
        }
        catch (RunException ex)
        {
            StatusText.Text = "Не запущено: " + ex.Message;
            return;
        }

        await SaveAllAsync(); // the run sees what is on screen

        // One run at a time: a new one replaces the last tab (stopping it if it still runs).
        if (_runSession is { } previous)
        {
            CloseTerminal(previous);
        }

        var script = Path.Combine(Path.GetTempPath(), "atoll-run", $"{Guid.NewGuid():N}.cmd");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            await File.WriteAllTextAsync(script, RunScript.Compose(plan, IsBatchProgram), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Не запущено: " + ex.Message;
            return;
        }

        var profile = new ShellProfile(RunProfileId, "▶ " + plan.Name, Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            new[] { "/d", "/c", script }, ShellKind.Cmd);
        var session = new TerminalSession(profile, "▶ " + plan.Name);
        session.Exited += OnTerminalExited;
        OpenTerminalPanel();
        TerminalHost.Children.Add(session.View);
        _terminals.Add(session);
        ApplyTerminalTheme(session);
        ActivateTerminal(session);

        _runSession = session;
        _runScript = script;
        _runFolder = plan.WorkingDirectory;
        _runLocations = new();
        _runLocationIndex = -1;
        _runClock.Restart();
        UpdateRunButton();
        StatusText.Text = plan.Steps.Count > 1
            ? $"Запуск: {plan.Name} ({string.Join(" → ", plan.Steps.Select(s => s.Title))})"
            : $"Запуск: {plan.Name}";
        await session.StartAsync(plan.WorkingDirectory);
    }

    /// <summary>The selected configuration, or the current file by its language's runner; null (with a status) when there is nothing to run.</summary>
    private async Task<RunPlan?> PlanRunAsync()
    {
        var root = _tree.RootPath;
        if (_runTarget is { } name)
        {
            if (root is null)
            {
                StatusText.Text = "Не запущено: конфигурации берутся из папки проекта, а она не открыта";
                return null;
            }

            var (projectCompiler, msvc) = await CppCompilersAsync();
            var configurations = RunPlanner.Merge(ProjectConfigurations.Detect(root, projectCompiler), RunPlanner.Load(root));
            var configured = RunPlanner.ForConfiguration(configurations, name, new RunContext(_active?.FilePath, root));
            return configured.Compiler switch
            {
                RunCompiler.Default when projectCompiler is null =>
                    throw new RunException("нет компилятора C/C++ — установите его в «Настройки» → «Инструменты» → C++"),
                RunCompiler.Default => configured with { Setup = projectCompiler == CppCompilers.Msvc ? msvc : null },
                RunCompiler.Msvc => configured with
                {
                    Setup = msvc ?? throw new RunException("этот проект собирается компилятором Microsoft (MSVC), а он не установлен — «Настройки» → «Инструменты» → C++"),
                },
                RunCompiler.Preset => configured with { Setup = msvc },
                _ => configured,
            };
        }

        if (_active?.FilePath is not { } file)
        {
            StatusText.Text = "Нечего запускать: откройте файл или выберите конфигурацию в списке рядом с ▶";
            return null;
        }

        var language = _languages.LanguageIdFor(file);
        if (RunPlanner.RunnerFor(language, _languages.Runners) is { NeedsCompiler: true })
        {
            var (compiler, msvc) = await CppCompilersAsync();
            var compiled = RunPlanner.ForFile(file, language, _languages.Runners, new RunContext(file, root), compiler);
            return compiled is null ? null : compiled with { Setup = compiler == CppCompilers.Msvc ? msvc : null };
        }

        if (RunPlanner.ForFile(file, language, _languages.Runners, new RunContext(file, root)) is { } plan)
        {
            return plan;
        }

        var languageName = _languages.FindById(language)?.Name ?? Path.GetExtension(file);
        StatusText.Text = $"Не запущено: для «{languageName}» нет запуска — включите плагин языка или опишите конфигурацию («Изменить конфигурации…» у ▶)";
        return null;
    }

    /// <summary>
    /// The default C/C++ compiler (the user's choice, else the free one, else MSVC), and MSVC's environment —
    /// vcvarsall.bat of the Visual Studio / Build Tools installation for this machine — when MSVC is installed.
    /// </summary>
    private async Task<(string? Compiler, RunSetup? MsvcSetup)> CppCompilersAsync()
    {
        var report = await GetToolchainAsync();
        var compiler = CppCompilers.Effective(_settings.CppCompiler, FreeCompilerFolder() is not null, report.CppInstance is not null);
        if (report.CppInstance?.VcVarsAll is { } vcvars)
        {
            var architecture = VisualStudioLocator.VcVarsArchitecture(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
            return (compiler, new RunSetup(vcvars, new[] { architecture }, "Компилятор Microsoft (vcvarsall)"));
        }

        return (compiler, null);
    }

    /// <summary>
    /// The folder of the free compiler (llvm-mingw: the one with bin\clang++.exe) — the IDE's copy, else one
    /// on the PATH the IDE started with — or null when there is none.
    /// </summary>
    private string? FreeCompilerFolder()
    {
        if (_languages.Tools.FirstOrDefault(t => t.Id == CppCompilers.Free) is { } definition && _toolStore.FindAny(definition) is { } installed)
        {
            return installed.Folder;
        }

        var system = ToolResolver.SystemLookup();
        var clang = system.FindAllOnPath("x86_64-w64-mingw32-clang++.exe").Concat(system.FindAllOnPath("aarch64-w64-mingw32-clang++.exe")).FirstOrDefault();
        return clang is null ? null : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(clang)));
    }

    private Task<DevEnvironmentResult>? _msvcEnvironment;
    private string? _msvcEnvironmentFor;

    /// <summary>
    /// The compiler language servers start for (clangd): the default one, with its folder (the free one —
    /// its own clangd finds the MinGW headers) or its environment (MSVC — INCLUDE, LIB… from vcvarsall.bat,
    /// captured once per installation). Null when there is no compiler.
    /// </summary>
    private async Task<CompilerContext?> CompilerContextAsync()
    {
        var (compiler, msvc) = await CppCompilersAsync();
        if (compiler == CppCompilers.Free)
        {
            return new CompilerContext(CppCompilers.Free, FreeCompilerFolder(), null);
        }

        if (compiler != CppCompilers.Msvc || msvc is null)
        {
            return null;
        }

        var key = msvc.Batch + "|" + string.Join(" ", msvc.Arguments);
        if (_msvcEnvironment is null || _msvcEnvironmentFor != key)
        {
            _msvcEnvironmentFor = key;
            _msvcEnvironment = DevEnvironment.CaptureAsync(ToolchainLookup.System, msvc.Batch, msvc.Arguments[0]);
        }

        var captured = await _msvcEnvironment;
        if (captured.Environment is null)
        {
            StatusText.Text = $"C/C++: окружение компилятора Microsoft не получено ({captured.Error}) — clangd запущен без него";
            _msvcEnvironment = null; // asked again next time
        }

        return new CompilerContext(CppCompilers.Msvc, null, captured.Environment?.Changed);
    }

    private void StopRun()
    {
        if (_runSession is { HasExited: false } session)
        {
            session.Stop();
            StatusText.Text = "Останавливаю…";
        }
    }

    /// <summary>The run's tab stays open with how it ended; the next run replaces it.</summary>
    private void OnRunExited(TerminalSession session, int exitCode)
    {
        var elapsed = _runClock.Elapsed;
        var time = elapsed.TotalSeconds < 10 ? $"{elapsed.TotalSeconds:0.0} с" : $"{elapsed.TotalSeconds:0} с";
        var stopped = exitCode == TerminalSession.StoppedExitCode;
        var how = stopped ? "Остановлено" : exitCode == 0 ? "Завершено" : $"Завершено с кодом {exitCode}";
        session.WriteNotice($"{how} · {time}");
        session.Title = (stopped ? "■ " : exitCode == 0 ? "✓ " : "✗ ") + session.Profile.Name.TrimStart('▶', ' ');
        if (session == _runSession)
        {
            StatusText.Text = stopped ? $"Запуск остановлен · {time}"
                : exitCode == 0 ? $"Запуск завершён · {time}" : $"Запуск завершён с кодом {exitCode} · {time}";

            // Compiler errors and tracebacks in the output: F8 goes to them.
            _runLocations = OutputLocations.Find(session.ReadAllLines(), _runFolder ?? Environment.CurrentDirectory);
            _runLocationIndex = -1;
            if (_runLocations.Count > 0)
            {
                var errors = _runLocations.Count(l => l.IsError);
                var what = errors == _runLocations.Count ? $"ошибок: {errors}"
                    : errors == 0 ? $"предупреждений: {_runLocations.Count}"
                    : $"ошибок: {errors}, предупреждений: {_runLocations.Count - errors}";
                StatusText.Text += $" · {what} · F8 — к первой";
            }
            DeleteRunScript();
            UpdateRunButton();
        }
    }

    private void DeleteRunScript()
    {
        if (_runScript is { } script)
        {
            _runScript = null;
            try { File.Delete(script); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Whether a program is a batch file: by its extension, or — a bare name such as "npm" or "composer" —
    /// by what PATH finds first (PATHEXT order), which is what cmd would start.
    /// </summary>
    private static bool IsBatchProgram(string program)
    {
        if (RunScript.IsBatchFile(program))
        {
            return true;
        }

        if (Path.HasExtension(program) || program.Contains('\\') || program.Contains('/'))
        {
            return false;
        }

        var found = ToolchainLookup.System.FindAllOnPath(program).FirstOrDefault();
        return found is not null && RunScript.IsBatchFile(found);
    }
}
