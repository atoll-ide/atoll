using System.IO;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using GitPlugin.Core;

namespace GitPlugin.Rows;

/// <summary>
/// A row in the Git tab: a group header ("ИНДЕКС · 2") or a changed file with its status letter
/// and a button that stages (+) or unstages (−) it.
/// </summary>
public sealed class GitChangeRow
{
    private static readonly IBrush Modified = Brush("#E2C08D");
    private static readonly IBrush Added = Brush("#73C991");
    private static readonly IBrush Deleted = Brush("#F14C4C");
    private static readonly IBrush Renamed = Brush("#4FC1FF");
    private static readonly IBrush Conflict = Brush("#E5484D");

    private GitChangeRow() { }

    public static GitChangeRow Header(string text) => new() { IsHeader = true, HeaderText = text };

    /// <param name="staged">True for the "Индекс" group: the row shows the staged state and an unstage button.</param>
    public static GitChangeRow ForChange(GitChange change, bool staged)
    {
        var letter = change switch
        {
            { IsConflict: true } => 'U',
            { IsUntracked: true } => 'U',
            _ => staged ? change.Index : change.WorkTree
        };

        var (brush, tip) = change switch
        {
            { IsConflict: true } => (Conflict, "Конфликт слияния"),
            { IsUntracked: true } => (Added, "Новый файл, git его ещё не отслеживает"),
            _ => letter switch
            {
                'A' => (Added, "Добавлен"),
                'D' => (Deleted, "Удалён"),
                'R' => (Renamed, "Переименован"),
                'C' => (Renamed, "Скопирован"),
                _ => (Modified, "Изменён")
            }
        };

        var folder = Path.GetDirectoryName(change.Path.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        if (change.OriginalPath is not null)
        {
            folder = $"← {change.OriginalPath}";
        }

        return new GitChangeRow
        {
            Change = change,
            IsStagedRow = staged,
            FileName = Path.GetFileName(change.Path),
            Folder = folder,
            StatusLetter = letter.ToString(),
            StatusBrush = brush,
            StatusTip = tip,
            ActionGlyph = change.IsConflict ? "✓" : staged ? "−" : "+",
            ActionTip = change.IsConflict ? "Отметить конфликт решённым (git add)" : staged ? "Убрать из индекса" : "Добавить в индекс",
        };
    }

    public bool IsHeader { get; private init; }
    public string HeaderText { get; private init; } = "";

    public GitChange? Change { get; private init; }
    public bool IsStagedRow { get; private init; }
    public string FileName { get; private init; } = "";
    public string Folder { get; private init; } = "";
    public string StatusLetter { get; private init; } = "";
    public IBrush StatusBrush { get; private init; } = Modified;
    public string StatusTip { get; private init; } = "";
    public string ActionGlyph { get; private init; } = "";
    public string ActionTip { get; private init; } = "";

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
