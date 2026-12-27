using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Files and folders from the command line and from later starts ("Open in Atoll" in Explorer, <c>atoll .</c>):
/// a folder becomes the open project, a file opens in a tab. Later starts reach the window they are for through
/// <see cref="WindowLink"/> and bring it to the front.
/// </summary>
public partial class MainWindow
{
    private void OpenPaths(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                _ = OpenProjectAsync(path);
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
