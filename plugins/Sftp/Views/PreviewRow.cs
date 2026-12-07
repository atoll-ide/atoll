using Avalonia.Media;
using Avalonia.Media.Immutable;
using SftpPlugin.Core;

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
        ConflictChoice.KeepLocal => "оставить мою",
        ConflictChoice.KeepRemote => "взять с сервера",
        _ => "не трогать",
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
        var (glyph, brush, tip) = action.Kind switch
        {
            SyncActionKind.Upload => ("↑", UploadBrush, action.Remote is null ? "Новый файл: отправится на сервер" : "Изменён у вас: отправится на сервер"),
            SyncActionKind.Download => ("↓", DownloadBrush, action.Local is null ? "Новый на сервере: скачается" : "Изменён на сервере: скачается"),
            SyncActionKind.DeleteRemote => ("✕", DeleteBrush, "Удалён у вас: удалится на сервере"),
            SyncActionKind.DeleteLocal => ("✕", DeleteBrush, "Удалён на сервере: удалится у вас"),
            SyncActionKind.Verify => ("≟", VerifyBrush, "Одинаковый размер с обеих сторон: скачается для сравнения, ничего не перезапишется"),
            SyncActionKind.Conflict => ("!", ConflictBrush, ConflictTip(action.Conflict)),
            _ => ("·", Brushes.Gray, ""),
        };
        return new PreviewRow { Action = action, Glyph = glyph, GlyphBrush = brush, Tip = tip, Error = error };
    }

    private static string ConflictTip(ConflictKind kind) => kind switch
    {
        ConflictKind.BothChanged => "Изменён и у вас, и на сервере",
        ConflictKind.BothNew => "Есть с обеих сторон, содержимое разное, раньше не синхронизировался",
        ConflictKind.LocalChangedRemoteDeleted => "Изменён у вас, а на сервере удалён",
        ConflictKind.LocalDeletedRemoteChanged => "Удалён у вас, а на сервере изменён",
        _ => "Конфликт",
    };

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
