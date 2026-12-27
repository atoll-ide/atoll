using System;
using System.Diagnostics;
using Avalonia;

namespace Atoll.App;

class Program
{
    public static readonly Stopwatch StartupClock;

    // An explicit static constructor makes the clock start before Main runs.
    static Program()
    {
        StartupClock = Stopwatch.StartNew();
    }

    /// <summary>Set before the last window closes: the IDE starts again when this process is done.</summary>
    public static bool RestartRequested { get; set; }

    /// <summary>Set before the last window closes: this installer updates the IDE when this process is done, and starts it again.</summary>
    public static Atoll.Core.Updates.VerifiedSetup? SetupToRun { get; set; }

    /// <summary>A restarted IDE waits for the old process: until it ends, plugin files are locked and the data folder is taken.</summary>
    private const string RestartedFrom = "--restarted-from=";

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        StartupSpeed.Ask();

        // As it was given to us: PATH and the proxy variables are changed below, and a restarted IDE must not inherit that.
        var environment = Environment.GetEnvironmentVariables();
        WindowLink.CleanEnvironment = environment;
        WaitForOldProcess(args);
        Startup.ReadSettingsAhead();

        // Paths to open ("Open in Atoll", `atoll .`): relative to the folder the IDE was started from, so they are
        // made absolute before the current folder changes below.
        var startFolder = Environment.CurrentDirectory;
        var paths = new System.Collections.Generic.List<string>();
        foreach (var arg in args)
        {
            if (arg.Length > 0 && !arg.StartsWith('-'))
            {
                try
                {
                    paths.Add(System.IO.Path.GetFullPath(arg, startFolder));
                }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
                {
                    // Not a path: ignored.
                }
            }
        }

        // Settings, plugin manifests and the UI language are read here: the window's texts are taken from it as it is
        // built. When open windows take the paths, this start ends.
        if (!WindowLink.Start(args, paths, Startup.RunFor))
        {
            return;
        }

        // Windows looks for a program started by name ("git", "node") in the current folder of the process
        // that starts it, before PATH. Started from a project's folder, the IDE would run that project's
        // git.exe: the IDE's own folder is the current one instead (docs/SECURITY.md, S9). Terminals,
        // servers and runs get their folder explicitly.
        Environment.CurrentDirectory = AppContext.BaseDirectory;

        // The IDE's own tools (tools\<id>@<version>) go to the front of this process's PATH before
        // anything starts a process: terminals, servers and runs see them, the system does not.
        MainWindow.ApplyToolEnvironment();

        Atoll.Core.Network.IdeProxy.SetUser(Startup.Settings.Proxy);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        if (SetupToRun is { } setup ? !InstalledCopy.Update(setup, start => UseEnvironment(start, environment)) : RestartRequested)
        {
            StartAgain(environment);
        }
    }

    private static void StartAgain(System.Collections.IDictionary environment)
    {
        if (Environment.ProcessPath is not { } program)
        {
            return;
        }

        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        start.ArgumentList.Add(RestartedFrom + Environment.ProcessId);
        UseEnvironment(start, environment);
        Process.Start(start)?.Dispose();
    }

    internal static void UseEnvironment(ProcessStartInfo start, System.Collections.IDictionary environment)
    {
        start.Environment.Clear();
        foreach (System.Collections.DictionaryEntry variable in environment)
        {
            start.Environment[(string)variable.Key] = (string?)variable.Value;
        }
    }

    private static void WaitForOldProcess(string[] args)
    {
        foreach (var arg in args)
        {
            if (!arg.StartsWith(RestartedFrom, StringComparison.Ordinal) || !int.TryParse(arg.AsSpan(RestartedFrom.Length), out var id))
            {
                continue;
            }

            try
            {
                using var old = Process.GetProcessById(id);
                old.WaitForExit(10_000);
                StartupClock.Restart(); // the wait is not part of the startup time
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone.
            }
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // ATOLL_RENDERING=software draws without the graphics card: a way around a broken driver, and less memory
            // (the driver's own libraries are not loaded). The default is the GPU (ANGLE over DirectX), then software.
            .With(new Win32PlatformOptions
            {
                RenderingMode = string.Equals(Environment.GetEnvironmentVariable("ATOLL_RENDERING") ?? Startup.Settings.Rendering,
                    "software", StringComparison.OrdinalIgnoreCase)
                    ? [Win32RenderingMode.Software]
                    : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
