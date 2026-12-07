using System.Collections.Generic;

namespace SftpPlugin.Core;

/// <summary>What a new sync profile excludes before the user changes anything.</summary>
public static class SyncDefaults
{
    /// <summary>Never worth sending to a server.</summary>
    public static readonly IReadOnlyList<string> Common =
    [
        ".git/",
        ".svn/",
        ".hg/",
        ".idea/",
        ".vscode/",
        "node_modules/",
        ".DS_Store",
        "Thumbs.db",
        "desktop.ini",
        "*" + SyncPaths.TempSuffix,
    ];

    /// <summary>
    /// A WordPress site: media uploads (often gigabytes, managed by the site itself), caches and
    /// temporary update folders.
    /// </summary>
    public static readonly IReadOnlyList<string> WordPress =
    [
        "/wp-content/uploads/",
        "/wp-content/cache/",
        "/wp-content/upgrade/",
        "/wp-content/backups/",
        "/wp-content/ai1wm-backups/",
        "/wp-content/updraft/",
        "/wp-content/debug.log",
    ];
}
