using System.Collections.Generic;
using System.IO;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Files and folders from the command line and from later starts ("Open in Atoll" in Explorer, <c>atoll .</c>):
/// a folder becomes the open project, a file opens in a tab. Later starts reach this window through
/// <see cref="SingleInstance"/> and bring it to the front.
/// </summary>
public partial class MainWindow
{
    private readonly CancellationTokenSource _listening = new();

    /// <summary>After the session is restored: the paths of this start, then listening for the next starts.</summary>
    private void StartCommandLine()
    {
        OpenPaths(Startup.PathsToOpen);
        Closed += (_, _) => _listening.Cancel();
        _ = SingleInstance.ListenAsync(paths => Dispatcher.UIThread.Post(() =>
        {
            OpenPaths(paths);
            BringToFront();
        }), _listening.Token);
    }

    private void OpenPaths(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                OpenFolder(path);
                SaveSession();
            }
            else if (File.Exists(path))
            {
                _ = OpenFileAsync(path, activate: true);
            }
            else
            {
                StatusText.Text = L.T("commandLine.notFound", "Not found: {0}", path);
            }
        }
    }

    /// <summary>Windows lets a background process only flash the taskbar; topmost for a moment brings the window up.</summary>
    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Topmost = true;
        Topmost = false;
        Activate();
    }
}
