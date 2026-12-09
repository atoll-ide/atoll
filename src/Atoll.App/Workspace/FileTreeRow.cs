using System;
using Avalonia;
using Avalonia.Media;
using Atoll.App.Common;

namespace Atoll.App.Workspace;

/// <summary>
/// One visible row of the file tree. The tree is a flat list of rows with indentation:
/// expanding a folder inserts its children right after it. Simple, fast and fully virtualized.
/// </summary>
public sealed class FileTreeRow : ObservableObject
{
    private bool _isExpanded;

    public FileTreeRow(string name, string fullPath, bool isDirectory, int depth)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        Depth = depth;
        IconBrush = isDirectory ? FileIcons.Folder : FileIcons.For(fullPath);
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public int Depth { get; }
    public IBrush IconBrush { get; }

    /// <summary>What a screen reader says for the row (a list item's automation name comes from it).</summary>
    public override string ToString() => Name;

    public Thickness Indent => new(Depth * 14, 0, 0, 0);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (Set(ref _isExpanded, value))
            {
                Raise(nameof(ChevronTransform));
            }
        }
    }

    private IBrush? _markBrush;
    private string _markLetter = "";
    private string? _markToolTip;

    /// <summary>Color of the name from a plugin's mark (git status); null — the usual text color.</summary>
    public IBrush? MarkBrush => _markBrush;

    /// <summary>"M", "U", "!" on the right; "•" for a folder with changes inside.</summary>
    public string MarkLetter => _markLetter;

    public string? MarkToolTip => _markToolTip;

    public bool HasMark => _markBrush is not null;

    public void SetMark(IBrush? brush, string letter, string? toolTip)
    {
        var changed = !Equals(brush, _markBrush) || letter != _markLetter || toolTip != _markToolTip;
        if (!changed)
        {
            return;
        }

        var hadMark = HasMark;
        _markBrush = brush;
        _markLetter = letter;
        _markToolTip = toolTip;
        Raise(nameof(MarkBrush));
        Raise(nameof(MarkLetter));
        Raise(nameof(MarkToolTip));
        if (hadMark != HasMark)
        {
            Raise(nameof(HasMark));
        }
    }

    /// <summary>The folder's chevron points right, and down when the folder is open.</summary>
    public ITransform? ChevronTransform => IsExpanded ? Down : null;

    private static readonly ITransform Down = new Avalonia.Media.Immutable.ImmutableTransform(Matrix.CreateRotation(Math.PI / 2));

    /// <summary>A folder or a page, drawn as a line in the type's color (<see cref="IconBrush"/>).</summary>
    public Geometry Icon => IsDirectory ? FileIcons.FolderShape : FileIcons.FileShape;
}
