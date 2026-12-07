using Avalonia.Media;
using Avalonia.Media.Immutable;
using Atoll.App.Workspace;
using Atoll.Core.Terminal;
using Atoll.Core.Localization;

namespace Atoll.App.Terminals;

/// <summary>A line of the terminal completion popup: icon, name and a short hint on the right.</summary>
public sealed class CompletionRow
{
    private static readonly Geometry FolderIcon = Geometry.Parse("M 0,1.5 L 4,1.5 L 5.5,3 L 11,3 L 11,10 L 0,10 Z");
    private static readonly Geometry FileIcon = Geometry.Parse("M 1,0 L 6.5,0 L 10,3.5 L 10,11 L 1,11 Z");
    private static readonly Geometry BranchIcon = Geometry.Parse(
        "M 2,0 A 2,2 0 1 1 2,4 A 2,2 0 1 1 2,0 Z M 2,8 A 2,2 0 1 1 2,12 A 2,2 0 1 1 2,8 Z " +
        "M 9,1 A 2,2 0 1 1 9,5 A 2,2 0 1 1 9,1 Z M 1.4,4 L 2.6,4 L 2.6,8 L 1.4,8 Z M 8.4,5 L 9.6,5 L 9.6,6.5 Q 9.6,8 2.6,9 L 2.6,7.8 Q 8.4,7 8.4,6.5 Z");
    private static readonly Geometry TagIcon = Geometry.Parse("M 0,0 L 6,0 L 11,5.5 L 6,11 L 0,11 Z");

    private static readonly IBrush BranchBrush = new ImmutableSolidColorBrush(Color.Parse("#6BC46D"));
    private static readonly IBrush RemoteBrush = new ImmutableSolidColorBrush(Color.Parse("#5FA8D3"));
    private static readonly IBrush TagBrush = new ImmutableSolidColorBrush(Color.Parse("#D19A66"));

    public CompletionRow(CompletionItem item)
    {
        Item = item;
        (Icon, IconBrush, Hint) = item.Kind switch
        {
            CompletionKind.Folder => (FolderIcon, FileIcons.Folder, L.T("terminal.completion.folder", "folder")),
            CompletionKind.File => (FileIcon, FileIcons.For(item.Label), L.T("terminal.completion.file", "file")),
            CompletionKind.Branch => (BranchIcon, BranchBrush, L.T("terminal.completion.branch", "branch")),
            CompletionKind.RemoteBranch => (BranchIcon, RemoteBrush, item.Detail ?? "remote"),
            CompletionKind.Remote => (BranchIcon, RemoteBrush, "remote"),
            _ => (TagIcon, TagBrush, L.T("terminal.completion.tag", "tag")),
        };
    }

    public CompletionItem Item { get; }

    public string Label => Item.Label;

    public Geometry Icon { get; }

    public IBrush IconBrush { get; }

    public string Hint { get; }
}
