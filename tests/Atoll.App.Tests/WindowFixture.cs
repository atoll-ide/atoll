using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using Atoll.App;

namespace Atoll.App.Tests;

/// <summary>All tests of the window share it: Avalonia starts once in a process.</summary>
[CollectionDefinition(Name)]
public sealed class WindowTests : ICollectionFixture<WindowFixture>
{
    public const string Name = "window";
}

/// <summary>
/// The real window without a screen, one for all tests: its own thread, an empty data folder, the plugins
/// that the build puts next to the IDE, a small project with a text file open.
/// </summary>
public sealed class WindowFixture : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "atoll-app-tests-" + Guid.NewGuid().ToString("N"));
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;

    public WindowFixture()
    {
        var project = Directory.CreateDirectory(Path.Combine(_folder, "project")).FullName;
        File.WriteAllText(Path.Combine(project, "notes.txt"), "first line\nsecond line\nthird line\n");
        var data = Directory.CreateDirectory(Path.Combine(_folder, "data")).FullName;
        File.WriteAllText(Path.Combine(data, "settings.json"), """{ "IsFirstRun": false, "WelcomeShown": true, "CheckForUpdates": false, "Language": "en" }""");
        Environment.SetEnvironmentVariable("ATOLL_DATA_DIR", data);

        _thread = new Thread(() => Run(project)) { IsBackground = true, Name = "Avalonia" };
        _thread.Start();
        if (!_ready.Task.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("The window did not open.");
        }
    }

    public MainWindow Window { get; private set; } = null!;

    /// <summary>Whether the very first file, opened at the start, took the keyboard.</summary>
    public bool TypingInCodeAtStart { get; private set; }

    /// <summary>Runs on the window's thread and waits until the window is done with what it caused.</summary>
    public T On<T>(Func<MainWindow, T> read) => Dispatcher.UIThread.Invoke(() =>
    {
        Settle();
        var result = read(Window);
        Settle();
        return result;
    });

    /// <summary>Starts something on the window's thread and waits for its end; the window goes on meanwhile.</summary>
    public async Task<T> OnAsync<T>(Func<MainWindow, Task<T>> start)
    {
        var result = await Dispatcher.UIThread.InvokeAsync(() => start(Window)).WaitAsync(TimeSpan.FromSeconds(30));
        On(_ => 0);
        return result;
    }

    public Task OnAsync(Func<MainWindow, Task> start) => OnAsync(async w =>
    {
        await start(w);
        return 0;
    });

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(10));
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a temporary folder: the system clears it
        }
    }

    public static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private void Run(string project)
    {
        try
        {
            Startup.Run();
            var life = new ClassicDesktopStyleApplicationLifetime { Args = [], ShutdownMode = ShutdownMode.OnExplicitShutdown };
            AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont().SetupWithLifetime(life);
            Window = (MainWindow)life.MainWindow!;
            Window.Width = 1240;
            Window.Height = 760;
            Window.Show();
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await Window.OpenForTestsAsync(project, Path.Combine(project, "notes.txt"));
                    Settle();
                    TypingInCodeAtStart = Window.IsTypingInCodeForTests;
                    _ready.SetResult();
                }
                catch (Exception e)
                {
                    _ready.SetException(e);
                }
            }, DispatcherPriority.Background);
            Dispatcher.UIThread.MainLoop(_stop.Token);
        }
        catch (Exception e)
        {
            _ready.TrySetException(e);
        }
    }
}
