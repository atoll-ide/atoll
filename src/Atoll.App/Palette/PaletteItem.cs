using System;
using Avalonia.Media;

namespace Atoll.App.Palette;

/// <summary>One row in the palette: a file to open or a command to run.</summary>
public sealed class PaletteItem
{
    public PaletteItem(string title, string? detail, string? shortcut, IBrush icon, Action? execute)
    {
        Title = title;
        Detail = detail ?? "";
        Shortcut = shortcut ?? "";
        IconBrush = icon;
        Execute = execute;
    }

    public string Title { get; }
    public string Detail { get; }
    public string Shortcut { get; }
    public IBrush IconBrush { get; }

    /// <summary>Null for informational rows (e.g. "open a folder first").</summary>
    public Action? Execute { get; }
}
