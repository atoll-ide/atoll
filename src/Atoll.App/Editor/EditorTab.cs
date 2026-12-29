using System;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Document;
using Atoll.App.Common;
using Atoll.App.Workspace;
using Atoll.Core.Editing;
using Atoll.Core.Files;

namespace Atoll.App.Editor;

public enum TabKind
{
    File,
    Settings,

    /// <summary>Read-only view of a git diff.</summary>
    Diff,

    /// <summary>A control shown as a tab: a plugin's view (e.g. git history) or the plugins page.</summary>
    View
}

/// <summary>An open tab: a file with its own document, a read-only diff, the settings page or a view.</summary>
public sealed class EditorTab : ObservableObject
{
    private bool _isDirty;
    private bool _isActive;

    private EditorTab(TabKind kind, string title, string? filePath, IBrush iconBrush)
    {
        Kind = kind;
        Title = title;
        FilePath = filePath;
        IconBrush = iconBrush;
    }

    /// <param name="grammarScope">TextMate grammar (e.g. "source.ts"), or null for no highlighting.</param>
    /// <param name="languageName">Shown in the status bar.</param>
    public static EditorTab ForFile(string path, TextDocument document, TextFileFormat format, string? grammarScope,
        string languageName, IndentStyle detectedIndent, IndentStyle defaultIndent, EditorConfigRules rules, bool isLarge = false)
    {
        return new EditorTab(TabKind.File, System.IO.Path.GetFileName(path), path, FileIcons.For(path))
        {
            Document = document,
            Format = format,
            GrammarScope = grammarScope,
            LanguageName = languageName,
            Indent = rules.Apply(detectedIndent, defaultIndent),
            DetectedIndent = detectedIndent,
            Rules = rules,
            IsLarge = isLarge
        };
    }

    public static EditorTab ForSettings(string title) =>
        new(TabKind.Settings, title, null, FileIcons.Settings);

    /// <param name="viewKey">Identifies the view, so opening it again reuses the tab.</param>
    public static EditorTab ForView(string viewKey, string title, Control content) =>
        new(TabKind.View, title, null, FileIcons.Folder)
        {
            ViewKey = viewKey,
            ViewContent = content
        };

    /// <param name="diffKey">Identifies the diff (file + staged/unstaged), so reopening it reuses the tab.</param>
    public static EditorTab ForDiff(string title, string diffKey, string sourcePath, TextDocument document, string? grammarScope)
    {
        return new EditorTab(TabKind.Diff, title, null, FileIcons.For(sourcePath))
        {
            Document = document,
            GrammarScope = grammarScope,
            LanguageName = "Diff",
            DiffKey = diffKey,
            DiffSourcePath = sourcePath
        };
    }

    /// <summary>File and diff tabs show the text editor; the settings tab does not.</summary>
    public bool HasEditor => Kind is TabKind.File or TabKind.Diff;

    public string? DiffKey { get; private init; }
    public string? ViewKey { get; private init; }
    public Control? ViewContent { get; private init; }
    public string? DiffSourcePath { get; private init; }

    public TabKind Kind { get; }
    public string Title { get; }
    public string? FilePath { get; }
    public IBrush IconBrush { get; }

    public TextDocument? Document { get; private init; }
    public TextFileFormat? Format { get; set; }
    /// <summary>Changes when a language plugin is turned on or off.</summary>
    public string? GrammarScope { get; set; }

    public string LanguageName { get; set; } = "";

    /// <summary>Opened without highlighting because the file is very large.</summary>
    public bool IsLarge { get; init; }

    /// <summary>Tabs or spaces: by the project's .editorconfig, else as the file itself has them.</summary>
    public IndentStyle Indent { get; set; } = IndentStyle.Default;

    /// <summary>What the text showed when it was opened (or the default of the settings).</summary>
    public IndentStyle DetectedIndent { get; private init; } = IndentStyle.Default;

    /// <summary>What the .editorconfig files say about this file.</summary>
    public EditorConfigRules Rules { get; set; } = EditorConfigRules.None;

    /// <summary>The line endings the file still has on disk after they were converted in the editor; null otherwise.</summary>
    public LineEnding? LineEndingOnDisk { get; set; }

    /// <summary>The file as plugins see it; only for file tabs.</summary>
    public EditorDocument? EditorDocument { get; set; }

    /// <summary>A plugin's pane shown next to the code or instead of it (the Markdown preview), or null.</summary>
    public EditorPaneHandle? Pane { get; set; }

    /// <summary>The half of the editor area the tab is in.</summary>
    public EditorGroup? Group { get; set; }

    /// <summary>
    /// The same file's tab in the other half, or null. Both share the document (text, undo, unsaved state,
    /// the file plugins see); the caret, scrolling and folding are each tab's own.
    /// </summary>
    public EditorTab? Twin { get; private set; }

    /// <summary>A second tab for this file (for the other half); both become each other's twins.</summary>
    public EditorTab CreateTwin()
    {
        if (Kind != TabKind.File || Twin is not null)
        {
            throw new InvalidOperationException("Only a file tab without a twin can get one");
        }

        var twin = new EditorTab(Kind, Title, FilePath, IconBrush)
        {
            Document = Document,
            Format = Format,
            GrammarScope = GrammarScope,
            LanguageName = LanguageName,
            Indent = Indent,
            DetectedIndent = DetectedIndent,
            Rules = Rules,
            LineEndingOnDisk = LineEndingOnDisk,
            IsLarge = IsLarge,
            EditorDocument = EditorDocument,
            Foldings = Foldings is null ? null : new(Foldings),
            FoldedStarts = FoldedStarts is null ? null : new(FoldedStarts),
            CaretOffset = CaretOffset,
            ScrollOffset = ScrollOffset,
            _isDirty = _isDirty,
        };
        Twin = twin;
        twin.Twin = this;
        return twin;
    }

    /// <summary>The tab is closing while its twin stays: they are no longer linked.</summary>
    public void Unlink()
    {
        if (Twin is { } twin)
        {
            twin.Twin = null;
            Twin = null;
        }
    }

    /// <summary>Hints inside the lines, once they were asked for.</summary>
    public InlayHintStore? InlayHints { get; set; }

    /// <summary>Foldable blocks last computed for the file (kept while the tab is in the background).</summary>
    public System.Collections.Generic.List<AvaloniaEdit.Folding.NewFolding>? Foldings { get; set; }

    /// <summary>Start offsets of the blocks the user folded.</summary>
    public System.Collections.Generic.HashSet<int>? FoldedStarts { get; set; }

    /// <summary>Scroll position remembered while the tab is in the background (null: not shown yet).</summary>
    public (double Horizontal, double Vertical)? ScrollOffset { get; set; }

    /// <summary>Caret position remembered while the tab is in the background.</summary>
    public int CaretOffset { get; set; }

    /// <summary>For a screen reader: it does not see the dot of unsaved edits.</summary>
    public string SpokenTitle => IsDirty ? Atoll.Core.Localization.L.T("tabs.unsaved", "{0}, not saved", Title) : Title;

    public string ToolTip => FilePath ?? DiffSourcePath ?? Title;

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (Set(ref _isDirty, value))
            {
                Raise(nameof(SpokenTitle));
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }
}
