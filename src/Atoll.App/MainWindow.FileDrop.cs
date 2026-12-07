using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Atoll.App;

/// <summary>
/// Files and folders dragged from Explorer onto the window: a folder becomes the open project, files open in
/// tabs — the same as "Open in Atoll" (<see cref="OpenPaths"/>). Tabs dragged inside the window use their own
/// pointer handling (MainWindow.TabDrag.cs), not this.
/// </summary>
public partial class MainWindow
{
    private void InitFileDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);
    }

    private static void OnFileDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnFileDrop(object? sender, DragEventArgs e)
    {
        var paths = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(item => item.TryGetLocalPath())
            .OfType<string>()
            .ToList();
        if (paths.Count == 0)
        {
            return;
        }

        e.Handled = true;
        OpenPaths(paths);
    }
}
