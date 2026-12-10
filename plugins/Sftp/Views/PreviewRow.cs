using Avalonia.Media;
using Avalonia.Media.Immutable;
using SftpPlugin.Core;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace SftpPlugin.Views;

/// <summary>A line of the preview: a group header or one file with what will happen to it.</summary>
public sealed class PreviewRow
{
    public static readonly IBrush UploadBrush = Brush("#73C991");
    public static readonly IBrush DownloadBrush = Brush("#4FC1FF");
    public static readonly IBrush DeleteBrush = Brush("#F14C4C");
    public static readonly IBrush ConflictBrush = Brush("#E5484D");
    public static readonly IBrush VerifyBrush = Brush("#E2C08D");

    private PreviewRow()
    {
    }

    public bool IsHeader { get; private init; }
    public string HeaderText { get; private init; } = "";

    public SyncAction? Action { get; set; }
    public string Glyph { get; private init; } = "";

    /// <summary>The action's icon (<see cref="Icons"/>); null — <see cref="Glyph"/> as text.</summary>
    public string? Icon { get; private init; }
    public IBrush GlyphBrush { get; private init; } = Brushes.Gray;
    public string Tip { get; private init; } = "";

    /// <summary>Why the step failed last time; shown instead of the folder.</summary>
    public string? Error { get; init; }

    /// <summary>Conflicts only: which version wins; null — leave the file as it is on both sides.</summary>
    public ConflictChoice? Choice { get; set; }

    public bool IsConflict => Action?.Kind == SyncActionKind.Conflict;

    public string FileName => Action is null ? "" : Action.Path[(Action.Path.LastIndexOf('/') + 1)..];

    public string Folder => Action is null ? "" : Action.Path.LastIndexOf('/') is var slash && slash > 0 ? Action.Path[..slash] : "";

    public string ChoiceText => Choice switch
    {
        ConflictChoice.KeepLocal => L.T("sftp.choice.keepMine", "keep mine"),
        ConflictChoice.KeepRemote => L.T("sftp.choice.takeServer", "take the server's"),
        _ => L.T("sftp.choice.leave", "leave alone"),
    };

    /// <summary>The step to run, or null (an unresolved conflict).</summary>
    public SyncAction? Chosen => Action switch
    {
        null => null,
        { Kind: SyncActionKind.Conflict } => Choice is { } choice ? Action.Resolve(choice) : null,
        _ => Action,
    };

    public static PreviewRow Header(string text) => new() { IsHeader = true, HeaderText = text };

    public static PreviewRow For(SyncAction action, string? error = null)
    {
        var (icon, brush, tip) = action.Kind switch
        {
            SyncActionKind.Upload => (Icons.Push, UploadBrush, action.Remote is null ? L.T("sftp.action.uploadNew", "New file: will be uploaded to the server") : L.T("sftp.action.uploadChanged", "Changed on your side: will be uploaded to the server")),
            SyncActionKind.Download => (Icons.Pull, DownloadBrush, action.Local is null ? L.T("sftp.action.downloadNew", "New on the server: will be downloaded") : L.T("sftp.action.downloadChanged", "Changed on the server: will be downloaded")),
            SyncActionKind.DeleteRemote => (Icons.Close, DeleteBrush, L.T("sftp.action.deleteRemote", "Deleted on your side: will be deleted on the server")),
            SyncActionKind.DeleteLocal => (Icons.Close, DeleteBrush, L.T("sftp.action.deleteLocal", "Deleted on the server: will be deleted on your side")),
            SyncActionKind.Verify => (Icons.Compare, VerifyBrush, L.T("sftp.action.verify", "The same size on both sides: will be downloaded to compare, nothing is overwritten")),
            SyncActionKind.Conflict => (Icons.Warning, ConflictBrush, ConflictTip(action.Conflict)),
            _ => ((string?)null, Brushes.Gray, ""),
        };
        return new PreviewRow { Action = action, Icon = icon, Glyph = icon is null ? "·" : "", GlyphBrush = brush, Tip = tip, Error = error };
    }

    private static string ConflictTip(ConflictKind kind) => kind switch
    {
        ConflictKind.BothChanged => L.T("sftp.conflictKind.bothChanged", "Changed both on your side and on the server"),
        ConflictKind.BothNew => L.T("sftp.conflictKind.bothNew", "Exists on both sides with different contents, never synced before"),
        ConflictKind.LocalChangedRemoteDeleted => L.T("sftp.conflictKind.localChanged", "Changed on your side and deleted on the server"),
        ConflictKind.LocalDeletedRemoteChanged => L.T("sftp.conflictKind.localDeleted", "Deleted on your side and changed on the server"),
        _ => L.T("sftp.conflictKind.other", "Conflict"),
    };

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
