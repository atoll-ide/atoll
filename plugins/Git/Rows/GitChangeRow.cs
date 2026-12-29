using System.IO;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using GitPlugin.Core;
using GitPlugin.Views;
using Atoll.Core.Localization;

namespace GitPlugin.Rows;

/// <summary>
/// A row in the Git tab: a group header ("ИНДЕКС · 2") or a changed file with its status letter
/// and a button that stages (+) or unstages (−) it.
/// </summary>
public sealed class GitChangeRow : ISpokenRow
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
            { IsConflict: true } => (Conflict, L.T("git.row.conflict", "Merge conflict")),
            { IsUntracked: true } => (Added, L.T("git.row.untracked", "New file, git does not track it yet")),
            _ => letter switch
            {
                'A' => (Added, StatusName('A')),
                'D' => (Deleted, StatusName('D')),
                'R' or 'C' => (Renamed, StatusName(letter)),
                _ => (Modified, StatusName(letter))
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
            ActionIcon = change.IsConflict ? CheckIcon : staged ? MinusIcon : PlusIcon,
            ActionTip = change.IsConflict ? L.T("git.row.markResolved", "Mark the conflict resolved (git add)") : staged ? L.T("git.row.unstage", "Unstage (Space)") : L.T("git.row.stage", "Stage (Space)"),
        };
    }

    internal static string StatusName(char letter) => letter switch
    {
        'A' => L.T("git.row.added", "Added"),
        'D' => L.T("git.row.deleted", "Deleted"),
        'R' => L.T("git.row.renamed", "Renamed"),
        'C' => L.T("git.row.copied", "Copied"),
        _ => L.T("git.row.modified", "Modified"),
    };

    public string Spoken => IsHeader ? HeaderText : SpokenRows.Join(FileName, StatusTip, IsStagedRow ? L.T("git.row.staged", "staged") : "", Folder);

    public bool IsHeader { get; private init; }
    public string HeaderText { get; private init; } = "";

    public GitChange? Change { get; private init; }
    public bool IsStagedRow { get; private init; }
    public string FileName { get; private init; } = "";
    public string Folder { get; private init; } = "";
    public string StatusLetter { get; private init; } = "";
    public IBrush StatusBrush { get; private init; } = Modified;
    public string StatusTip { get; private init; } = "";
    public Geometry? ActionIcon { get; private init; }
    public string ActionTip { get; private init; } = "";

    private static readonly Geometry CheckIcon = Geometry.Parse(Atoll.Sdk.UI.Icons.Check);
    private static readonly Geometry MinusIcon = Geometry.Parse(Atoll.Sdk.UI.Icons.Minus);
    private static readonly Geometry PlusIcon = Geometry.Parse(Atoll.Sdk.UI.Icons.Plus);

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
