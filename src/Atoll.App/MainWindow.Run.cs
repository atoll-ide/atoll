using System;
using System.Collections.Generic;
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
using Atoll.Core.Debugging;
using Atoll.Core.Running;
using Atoll.Core.Terminal;
using Atoll.Core.Toolchain;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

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

    /// <summary>The script of package.json <see cref="_runTarget"/> was when chosen, for the button's tip; F5 finds it anew.</summary>
    private PackageScript? _runScriptTarget;

    /// <summary>Folders the user runs without installed dependencies: not asked again in this window.</summary>
    private readonly HashSet<string> _runsWithoutInstall = new(StringComparer.OrdinalIgnoreCase);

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
        Command("run.start", L.T("command.run.withoutDebugging", "Run Without Debugging"), "Ctrl+F5", () => _ = RunWithoutDebuggingAsync());
        Command("run.stop", L.T("command.run.stop", "Stop the Run"), "Shift+F5", StopRunOrDebug, when: () => IsRunning || IsDebugging);
        Command("run.configure", L.T("command.run.configure", "Edit Run Configurations (.ide/run.json)"), null, () => _ = EditRunConfigurationsAsync());
        Command("run.nextLocation", L.T("command.run.nextLocation", "Next Error from the Run Output"), "F8", () => _ = GoToRunLocationAsync(+1), when: () => _runLocations.Count > 0);
        Command("run.previousLocation", L.T("command.run.previousLocation", "Previous Error from the Run Output"), "Shift+F8", () => _ = GoToRunLocationAsync(-1), when: () => _runLocations.Count > 0);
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
        StatusText.Text = L.T("run.location", "{0} of {1} · {2}", _runLocationIndex + 1, _runLocations.Count, location)
                          + (location.Message.Length > 0 ? $" · {location.Severity}: {location.Message}" : "")
                          + L.T("run.location.keys", " · F8 / Shift+F8 — next / back");
    }

    private void OnRunClick(object? sender, RoutedEventArgs e)
    {
        if (IsRunning)
        {
            StopRun();
        }
        else
        {
            _ = DebugOrContinueAsync();
        }
    }

    private void UpdateRunButton()
    {
        UpdateDebugBar();
        var debugs = _debugTarget is not null || (_runScriptTarget is { } script && CanDebugScript(script)) || (_runTarget is null && CanDebug(_active?.FilePath));
        RunButton.Content = IconView.Create(IsRunning ? Icons.Stop : Icons.Play, 17);
        ToolTip.SetTip(RunButton, IsRunning ? L.T("run.stop.tip", "Stop (Shift+F5)")
            : debugs ? L.T("run.debug.tip", "Debug (F5) · Ctrl+F5 — run without debugging") : L.T("run.start.tip", "Run (F5)"));
        Avalonia.Automation.AutomationProperties.SetName(RunButton, IsRunning ? L.T("run.stop", "Stop") : L.T("run.start", "Run"));
        RunTargetText.Text = _debugTarget ?? _runTarget ?? L.T("run.currentFile", "Current File");
    }

    /// <summary>
    /// Ctrl+F5: what is chosen, without the debugger. A debug configuration runs through it with "noDebug", and so does
    /// a file only a debugger can start (a page).
    /// </summary>
    private Task RunWithoutDebuggingAsync()
    {
        if (_debugTarget is { } configuration && !IsDebugging)
        {
            return StartDebuggingAsync(null, configuration, noDebug: true);
        }

        return _runTarget is null && !IsDebugging && _active?.FilePath is { } file && CanDebug(file)
               && RunPlanner.RunnerFor(_languages.LanguageIdFor(file), _languages.Runners) is null
            ? StartDebuggingAsync(file, null, noDebug: true)
            : StartRunAsync();
    }

    /// <summary>The list under the ▾: the current file, the project's configurations, editing them, stopping.</summary>
    private async void OnRunTargetClick(object? sender, RoutedEventArgs e)
    {
        // Read first, off the window's thread: a monorepo with "**" is walked folder by folder.
        var project = _tree.RootPath;
        var (found, broken) = project is null ? ([], null) : await Task.Run(() => ReadConfigurations(project));
        if (_tree.RootPath != project)
        {
            return; // another folder was opened meanwhile
        }

        var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
        // What the list is about: the choice is what ▶ (F5) next to it runs.
        menu.Items.Add(new MenuItem { Header = L.T("run.menu.title", "▶ and F5 run:"), IsEnabled = false });
        var file = _active?.FilePath;
        var current = new MenuItem
        {
            Header = file is null ? L.T("run.currentFile", "Current File") : L.T("run.currentFile.named", "Current File · {0}", Path.GetFileName(file)),
            Icon = _runTarget is null && _debugTarget is null ? IconView.Create(Icons.Check, 14) : null,
        };
        current.Click += (_, _) => SelectRunTarget(null);
        menu.Items.Add(current);

        if (_tree.RootPath is { } root)
        {
            if (broken is not null)
            {
                menu.Items.Add(new MenuItem { Header = L.T("run.jsonError", "Error in .ide/run.json:") + broken, IsEnabled = false });
            }
            else
            {
                var configurations = found;
                MenuItem Target(RunConfiguration configuration, string header)
                {
                    var item = new MenuItem
                    {
                        Header = new TextBlock { Text = header }, // text, not a header: "_" would underline the next letter
                        Icon = string.Equals(_runTarget, configuration.Name, StringComparison.OrdinalIgnoreCase) ? IconView.Create(Icons.Check, 14) : null,
                    };
                    Avalonia.Automation.AutomationProperties.SetName(item, header);
                    item.Click += (_, _) => SelectRunTarget(configuration.Name, configuration.Script);
                    return item;
                }

                // The project's own configurations, then the scripts of package.json, then a monorepo's packages, each
                // with its scripts in a submenu.
                foreach (var part in new[] { configurations.Where(c => c.Script is null), configurations.Where(c => c.Script is { Package: null }) })
                {
                    var items = part.Select(c => Target(c, c.Name)).ToList();
                    if (items.Count > 0)
                    {
                        menu.Items.Add(new Separator());
                        items.ForEach(i => menu.Items.Add(i));
                    }
                }

                var packages = configurations.Where(c => c.Script?.Package is not null).GroupBy(c => c.Script!.Package!).ToList();
                if (packages.Count > 0)
                {
                    menu.Items.Add(new Separator());
                }

                foreach (var package in packages)
                {
                    var parent = new MenuItem
                    {
                        Header = new TextBlock { Text = package.Key },
                        Icon = package.Any(c => string.Equals(_runTarget, c.Name, StringComparison.OrdinalIgnoreCase)) ? IconView.Create(Icons.Check, 14) : null,
                    };
                    Avalonia.Automation.AutomationProperties.SetName(parent, package.Key);
                    foreach (var configuration in package)
                    {
                        parent.Items.Add(Target(configuration, configuration.Script!.Name));
                    }

                    menu.Items.Add(parent);
                }
            }

            // Debug configurations (.ide/launch.json), only when some enabled plugin has a debugger.
            if (_languages.Debuggers.Count > 0)
            {
                try
                {
                    var launches = LaunchFile.Load(root);
                    if (launches.Count > 0)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(new MenuItem { Header = L.T("run.menu.debug", "Debug:"), IsEnabled = false });
                    }

                    foreach (var launch in launches)
                    {
                        var name = launch.Name;
                        var item = new MenuItem
                        {
                            Header = name,
                            Icon = string.Equals(_debugTarget, name, StringComparison.OrdinalIgnoreCase) ? IconView.Create(Icons.Check, 14) : IconView.Create(Icons.Debug, 14),
                        };
                        if (_languages.DebuggerOfType(launch.Type) is null)
                        {
                            item.IsEnabled = false;
                            ToolTip.SetTip(item, L.T("run.menu.debug.noDebugger", "No enabled plugin debugs “{0}”", launch.Type));
                        }

                        item.Click += (_, _) => SelectDebugTarget(name);
                        menu.Items.Add(item);
                    }
                }
                catch (RunException ex)
                {
                    menu.Items.Add(new MenuItem { Header = L.T("run.fileError", "Error in {0}", ex.Message), IsEnabled = false });
                }
            }
        }

        menu.Items.Add(new Separator());
        var edit = new MenuItem { Header = L.T("run.editConfigurations", "Edit Configurations…"), IsEnabled = _tree.RootPath is not null };
        ToolTip.SetTip(edit, _tree.RootPath is null ? L.T("run.editConfigurations.noFolder", "Configurations live in the project folder — open a folder") : L.T("run.editConfigurations.tip", ".ide/run.json in the project folder"));
        edit.Click += (_, _) => _ = EditRunConfigurationsAsync();
        menu.Items.Add(edit);
        if (_languages.Debuggers.Count > 0)
        {
            var editDebug = new MenuItem { Header = L.T("run.editDebugConfigurations", "Edit Debug Configurations…"), IsEnabled = _tree.RootPath is not null };
            ToolTip.SetTip(editDebug, L.T("run.editDebugConfigurations.tip", ".ide/launch.json in the project folder, as VS Code's launch.json"));
            editDebug.Click += (_, _) => _ = EditDebugConfigurationsAsync();
            menu.Items.Add(editDebug);
        }
        if (IsRunning)
        {
            var stop = new MenuItem { Header = L.T("run.stop", "Stop"), InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.F5, Avalonia.Input.KeyModifiers.Shift) };
            stop.Click += (_, _) => StopRun();
            menu.Items.Add(stop);
        }

        menu.ShowAt(RunTargetButton);
    }

    /// <summary>The project's configurations, found and written, or what is wrong with run.json.</summary>
    private static (List<RunConfiguration> Configurations, string? Error) ReadConfigurations(string root)
    {
        try
        {
            return (RunPlanner.Merge(ProjectConfigurations.Detect(root, compiler: null), RunPlanner.Load(root)).Configurations, null);
        }
        catch (RunException ex)
        {
            return ([], ex.Message);
        }
    }

    private void SelectRunTarget(string? configuration, PackageScript? script = null)
    {
        CloseBanner(InstallBanner, -1); // a question about the target before
        _runTarget = configuration;
        _runScriptTarget = script;
        _debugTarget = null;
        UpdateRunButton();
    }

    private void SelectDebugTarget(string configuration)
    {
        CloseBanner(InstallBanner, -1);
        _debugTarget = configuration;
        _runTarget = null;
        _runScriptTarget = null;
        UpdateRunButton();
    }

    /// <summary>Opens .ide/run.json of the project, creating it with an example first.</summary>
    private async Task EditRunConfigurationsAsync()
    {
        if (_tree.RootPath is not { } root)
        {
            StatusText.Text = L.T("run.configurations.noFolder", "Run configurations live in the project folder: open a folder (Ctrl+O)");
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
        if (!await TrustToRunAsync())
        {
            return;
        }

        var script = await FindRunScriptAsync();
        if (script is not null && !await PrepareScriptAsync(script))
        {
            return;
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
            StatusText.Text = L.T("run.notStarted", "Not started:") + ex.Message;
            return;
        }

        await RunInTerminalAsync(script is null ? plan : WithPackageManager(plan, script));
    }

    /// <summary>
    /// The plan with the package manager's full path: cmd looks for a bare name in the project's folder before PATH, and a
    /// "npm.cmd" there would run instead (S9).
    /// </summary>
    private static RunPlan WithPackageManager(RunPlan plan, PackageScript script) =>
        FindPackageManager(script) is { } path
            ? plan with { Steps = plan.Steps.Select(s => s.Program == script.Manager ? s with { Program = path } : s).ToList() }
            : plan;

    /// <summary>A run executes the project's own configurations and build: only in a trusted folder (S3).</summary>
    private async Task<bool> TrustToRunAsync()
    {
        if (TrustTarget() is not { } folder || _settings.IsTrusted(folder))
        {
            return true;
        }

        StatusText.Text = L.T("run.restricted", "Run is off in restricted mode: trust the folder first");
        await AskTrustAsync();
        return _settings.IsTrusted(folder);
    }

    /// <summary>The script of package.json the chosen configuration runs, as the files say now; null for anything else.</summary>
    private async Task<PackageScript?> FindRunScriptAsync()
    {
        if (_runTarget is not { } name || _tree.RootPath is not { } root)
        {
            return null;
        }

        var (configurations, _) = await Task.Run(() => ReadConfigurations(root)); // a broken run.json: the run says so
        return configurations.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Script;
    }

    /// <summary>F5 on the script debugs it: an enabled plugin has the Node.js debugger ("node", as in VS Code).</summary>
    private bool CanDebugScript(PackageScript script) => script.RunsOnNode && _languages.DebuggerOfType("node") is not null;

    /// <summary>The package manager's full path (PATH, the IDE's tools first), or null.</summary>
    private static string? FindPackageManager(PackageScript script) => ToolchainLookup.System.FindAllOnPath(script.Manager).FirstOrDefault();

    /// <summary>
    /// Whether a script can start: its package manager is there, and the dependencies are installed or the user goes on
    /// without them. The IDE never installs them by itself: "Install" of the strip runs the command it names.
    /// </summary>
    private async Task<bool> PrepareScriptAsync(PackageScript script)
    {
        if (FindPackageManager(script) is null)
        {
            StatusText.Text = script.Manager == "npm"
                ? L.T("run.script.noNpm", "Not started: npm was not found — install Node.js (nodejs.org) and restart the IDE")
                : L.T("run.script.noManager", "Not started: this project uses {0}, which was not found — install it (npm install -g {0})", script.Manager);
            return false;
        }

        if (_runsWithoutInstall.Contains(script.InstallFolder) || !PackageScripts.NeedsInstall(script))
        {
            return true;
        }

        StatusText.Text = L.T("run.script.waiting", "The answer above the editor is needed to run {0}", script.Name);
        var answer = await ShowBanner(InstallBanner,
            string.Equals(script.InstallFolder, _tree.RootPath?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                ? L.T("run.script.install", "The project's dependencies are not installed. “{0} install” downloads them", script.Manager)
                : L.T("run.script.installInto", "The project's dependencies are not installed. “{0} install” downloads them into {1}", script.Manager, script.InstallFolder),
            [L.T("tools.install", "Install"), L.T("run.script.runAnyway", "Run Without Them")]);
        CloseBanner(InstallBanner, -1);
        switch (answer)
        {
            case 0:
                await RunInTerminalAsync(WithPackageManager(PackageScripts.InstallPlan(script), script));
                return false;
            case 1:
                _runsWithoutInstall.Add(script.InstallFolder);
                return true;
            default:
                StatusText.Text = L.T("run.script.cancelled", "Not started: the dependencies are not installed");
                return false;
        }
    }

    private const string InstallBanner = "run.install";

    /// <summary>The plan in its own terminal tab.</summary>
    private async Task RunInTerminalAsync(RunPlan plan)
    {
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
            StatusText.Text = L.T("run.notStarted", "Not started:") + ex.Message;
            return;
        }

        var profile = new ShellProfile(RunProfileId, "▶ " + plan.Name, Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            new[] { "/d", "/c", script }, ShellKind.Cmd);
        var session = new TerminalSession(profile, "▶ " + plan.Name);
        session.Exited += OnTerminalExited;
        OpenTerminalPanel();
        TerminalHost.Children.Add(session.View);
        AttachSpeech(session);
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
            ? L.T("run.starting.steps", "Run: {0} ({1})", plan.Name, string.Join(" → ", plan.Steps.Select(s => s.Title)))
            : L.T("run.starting", "Run: {0}", plan.Name);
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
                StatusText.Text = L.T("run.notStarted.noFolder", "Not started: configurations come from the project folder, and no folder is open");
                return null;
            }

            // Without a C/C++ compiler in it there is no need to look for one (vswhere takes its time).
            var context = new RunContext(_active?.FilePath, root);
            var plain = await Task.Run(() =>
                RunPlanner.ForConfiguration(RunPlanner.Merge(ProjectConfigurations.Detect(root, compiler: null), RunPlanner.Load(root)), name, context));
            if (plain.Compiler == RunCompiler.None)
            {
                return plain;
            }

            var (projectCompiler, msvc) = await CppCompilersAsync();
            var configurations = RunPlanner.Merge(ProjectConfigurations.Detect(root, projectCompiler), RunPlanner.Load(root));
            var configured = RunPlanner.ForConfiguration(configurations, name, new RunContext(_active?.FilePath, root));
            return configured.Compiler switch
            {
                RunCompiler.Default when projectCompiler is null =>
                    throw new RunException(L.T("run.noCompiler", "no C/C++ compiler — install one in Settings → Tools → C++")),
                RunCompiler.Default => configured with { Setup = projectCompiler == CppCompilers.Msvc ? msvc : null },
                RunCompiler.Msvc => configured with
                {
                    Setup = msvc ?? throw new RunException(L.T("run.needsMsvc", "this project is built with the Microsoft compiler (MSVC), which is not installed — Settings → Tools → C++")),
                },
                RunCompiler.Preset => configured with { Setup = msvc },
                _ => configured,
            };
        }

        if (_active?.FilePath is not { } file)
        {
            StatusText.Text = L.T("run.nothing", "Nothing to run: open a file or choose a configuration in the list next to ▶");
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
        StatusText.Text = L.T("run.noRunner", "Not started: there is no way to run “{0}” — enable the language plugin or describe a configuration (“Edit Configurations…” next to ▶)", languageName);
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
            return (compiler, new RunSetup(vcvars, new[] { architecture }, L.T("run.msvcSetup", "Microsoft compiler (vcvarsall)")));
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
            StatusText.Text = L.T("run.msvcEnvFailed", "C/C++: the Microsoft compiler environment was not captured ({0}) — clangd started without it", captured.Error);
            _msvcEnvironment = null; // asked again next time
        }

        return new CompilerContext(CppCompilers.Msvc, null, captured.Environment?.Changed);
    }

    private void StopRun()
    {
        if (_runSession is { HasExited: false } session)
        {
            session.Stop();
            StatusText.Text = L.T("run.stopping", "Stopping…");
        }
    }

    /// <summary>The run's tab stays open with how it ended; the next run replaces it.</summary>
    private void OnRunExited(TerminalSession session, int exitCode)
    {
        var elapsed = _runClock.Elapsed;
        var time = elapsed.TotalSeconds < 10 ? L.T("run.seconds.short", "{0:0.0} s", elapsed.TotalSeconds) : L.T("run.seconds", "{0:0} s", elapsed.TotalSeconds);
        var stopped = exitCode == TerminalSession.StoppedExitCode;
        var how = stopped ? L.T("run.stopped", "Stopped") : exitCode == 0 ? L.T("run.finished", "Finished") : L.T("run.finishedWithCode", "Finished with code {0}", exitCode);
        session.WriteNotice($"{how} · {time}");
        session.Title = (stopped ? "■ " : exitCode == 0 ? "✓ " : "✗ ") + session.Profile.Name.TrimStart('▶', ' ');
        if (session == _runSession)
        {
            StatusText.Text = stopped ? L.T("run.status.stopped", "Run stopped · {0}", time)
                : exitCode == 0 ? L.T("run.status.finished", "Run finished · {0}", time) : L.T("run.status.finishedWithCode", "Run finished with code {0} · {1}", exitCode, time);

            // Compiler errors and tracebacks in the output: F8 goes to them.
            _runLocations = OutputLocations.Find(session.ReadAllLines(), _runFolder ?? Environment.CurrentDirectory);
            _runLocationIndex = -1;
            if (_runLocations.Count > 0)
            {
                var errors = _runLocations.Count(l => l.IsError);
                var what = errors == _runLocations.Count ? L.T("run.errors", "errors: {0}", errors)
                    : errors == 0 ? L.T("run.warnings", "warnings: {0}", _runLocations.Count)
                    : L.T("run.errorsAndWarnings", "errors: {0}, warnings: {1}", errors, _runLocations.Count - errors);
                StatusText.Text += L.T("run.locationsHint", " · {0} · F8 — to the first", what);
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
