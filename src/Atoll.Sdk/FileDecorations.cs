using System;
using System.Collections.Generic;

namespace Atoll.Sdk;

/// <summary>What happened to a file, as the file tree shows it. The IDE picks the colors for the theme.</summary>
public enum FileDecorationKind
{
    Modified,
    Added,
    Untracked,
    Renamed,
    Deleted,
    Conflict,

    /// <summary>Ignored (.gitignore and the like): the name is dimmed, everything inside too.</summary>
    Ignored,
}

/// <summary>A mark next to a file name: its kind, a short letter ("M", "U"…) and a tooltip.</summary>
public sealed record FileDecoration(FileDecorationKind Kind, string Letter, string ToolTip);

/// <summary>
/// A source of file tree marks (git status, for example). Paths are full paths; a folder that holds a
/// marked file gets a dot from the IDE itself.
/// </summary>
public interface IFileDecorationProvider
{
    /// <summary>The current marks by full path (any case on Windows).</summary>
    IReadOnlyDictionary<string, FileDecoration> Decorations { get; }

    /// <summary>The marks changed: the tree reads <see cref="Decorations"/> again.</summary>
    event Action? Changed;
}
