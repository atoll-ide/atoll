using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Media;
using Atoll.App.Common;
using Atoll.App.UI;
using Atoll.App.Workspace;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>File tree marks from plugins (git status): colored names, a letter on the right, a dot on folders.</summary>
public partial class MainWindow
{
    private readonly List<IFileDecorationProvider> _decorationProviders = new();
    private FileDecorationMap _decorations = FileDecorationMap.Empty;
    private PostOnce? _applyDecorations;

    IDisposable IIdeHost.AddFileDecorations(IFileDecorationProvider provider)
    {
        _decorationProviders.Add(provider);
        provider.Changed += OnDecorationsChanged;
        OnDecorationsChanged();
        return new ActionDisposable(() =>
        {
            provider.Changed -= OnDecorationsChanged;
            _decorationProviders.Remove(provider);
            OnDecorationsChanged();
        });
    }

    private void InitTreeMarks()
    {
        _applyDecorations = new PostOnce(ApplyDecorations);
        _tree.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } rows && !_decorations.IsEmpty)
            {
                foreach (FileTreeRow row in rows)
                {
                    Decorate(row);
                }
            }
        };
        ThemeChanged += OnDecorationsChanged; // the colors depend on the theme
    }

    /// <summary>Providers may report from any thread and several times in a row: rebuild once, on the UI thread.</summary>
    private void OnDecorationsChanged() => _applyDecorations?.Request();

    private void ApplyDecorations()
    {
        _decorations = new FileDecorationMap(_decorationProviders.Select(p => p.Decorations).ToList());
        foreach (var row in _tree.Rows)
        {
            Decorate(row);
        }
    }

    private void Decorate(FileTreeRow row)
    {
        if (row.IsDirectory)
        {
            var kind = _decorations.ForFolder(row.FullPath);
            row.SetMark(kind is { } k ? MarkBrush(k) : null, kind is null or FileDecorationKind.Ignored ? "" : "•",
                kind switch
                {
                    null => null,
                    FileDecorationKind.Ignored => L.T("tree.ignored", "Ignored (.gitignore)"),
                    FileDecorationKind.Conflict => L.T("tree.hasConflicts", "Has conflicts inside"),
                    _ => L.T("tree.hasChanges", "Has changes inside"),
                });
            return;
        }

        var mark = _decorations.ForFile(row.FullPath);
        row.SetMark(mark is null ? null : MarkBrush(mark.Kind), mark?.Letter ?? "", mark?.ToolTip);
    }

    /// <summary>Colors as in JetBrains and VS Code, a shade lighter on dark themes.</summary>
    private IBrush MarkBrush(FileDecorationKind kind)
    {
        var dark = _palette?.IsDark ?? true;
        var color = kind switch
        {
            FileDecorationKind.Modified or FileDecorationKind.Renamed => _palette?.Accent ?? Color.Parse("#7B93FF"),
            FileDecorationKind.Added or FileDecorationKind.Untracked => Color.Parse(dark ? "#73C991" : "#2E8B57"),
            FileDecorationKind.Deleted or FileDecorationKind.Conflict => Color.Parse(dark ? "#F48771" : "#C72E2E"),
            _ => _palette?.TextMuted ?? Color.Parse("#808080"),
        };
        return new SolidColorBrush(color);
    }
}
