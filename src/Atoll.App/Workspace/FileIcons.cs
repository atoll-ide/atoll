using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Atoll.App.Workspace;

/// <summary>The color of a file type (the line of its icon in the tree, the dot on tabs), and the shapes of the tree's icons.</summary>
public static class FileIcons
{
    private static readonly IBrush Default = Brush("#8A8F98");
    public static readonly IBrush Folder = Brush("#C9A45C");
    public static readonly IBrush Settings = Brush("#7B93FF");

    private static readonly Dictionary<string, IBrush> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = Brush("#9B6BDF"),
        [".csproj"] = Brush("#9B6BDF"),
        [".ts"] = Brush("#3D8EF0"),
        [".tsx"] = Brush("#3D8EF0"),
        [".js"] = Brush("#E8C547"),
        [".jsx"] = Brush("#E8C547"),
        [".php"] = Brush("#7A86B8"),
        [".py"] = Brush("#3B7BBF"),
        [".html"] = Brush("#E4633A"),
        [".htm"] = Brush("#E4633A"),
        [".css"] = Brush("#3D9BE0"),
        [".scss"] = Brush("#CF649A"),
        [".json"] = Brush("#B0B4BA"),
        [".md"] = Brush("#B0B4BA"),
        [".c"] = Brush("#5E97D0"),
        [".h"] = Brush("#5E97D0"),
        [".cpp"] = Brush("#5E97D0"),
        [".hpp"] = Brush("#5E97D0"),
        [".xml"] = Brush("#E08E45"),
        [".xaml"] = Brush("#E08E45"),
        [".axaml"] = Brush("#E08E45"),
        [".sql"] = Brush("#D9A24A"),
    };

    public static readonly Geometry FolderShape = Geometry.Parse(Atoll.Sdk.UI.Icons.Folder);
    public static readonly Geometry FileShape = Geometry.Parse(Atoll.Sdk.UI.Icons.File);
    public static readonly Geometry ChevronShape = Geometry.Parse(Atoll.Sdk.UI.Icons.Chevron);

    public static IBrush For(string path) =>
        ByExtension.TryGetValue(Path.GetExtension(path), out var brush) ? brush : Default;

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
