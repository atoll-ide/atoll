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

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Windows looks for a program started by name ("git", "node") in the current folder of the process
        // that starts it, before PATH. Started from a project's folder, the IDE would run that project's
        // git.exe: the IDE's own folder is the current one instead (docs/SECURITY.md, S9). Terminals,
        // servers and runs get their folder explicitly.
        Environment.CurrentDirectory = AppContext.BaseDirectory;

        // The IDE's own tools (tools\<id>@<version>) go to the front of this process's PATH before
        // anything starts a process: terminals, servers and runs see them, the system does not.
        MainWindow.ApplyToolEnvironment();

        // Settings, plugin manifests and the UI language: the window's texts are taken from it as it is built.
        Startup.Run();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
