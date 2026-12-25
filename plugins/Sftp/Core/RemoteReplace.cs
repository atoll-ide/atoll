using System;
using System.Threading.Tasks;

namespace SftpPlugin.Core;

/// <summary>
/// Puts an uploaded temporary file in the place of an existing one on a server whose rename does not replace.
/// The old file is moved aside, not deleted, until the new one is in place: whatever fails, one of them is there.
/// </summary>
public static class RemoteReplace
{
    /// <summary>The old file while it is replaced; the suffix keeps it out of listings.</summary>
    public static string BackupOf(string target) => target + ".old" + SyncPaths.TempSuffix;

    /// <param name="rename">Renames (from, to); must throw when it fails.</param>
    /// <param name="delete">Deletes a file; throws when there is none.</param>
    public static async Task ViaBackupAsync(string temp, string target, Func<string, string, Task> rename, Func<string, Task> delete)
    {
        var backup = BackupOf(target);
        try
        {
            await delete(backup).ConfigureAwait(false); // left by an earlier broken upload; the target is there, so it is old
        }
        catch (Exception)
        {
            // Usually there is none.
        }

        await rename(target, backup).ConfigureAwait(false);
        try
        {
            await rename(temp, target).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await rename(backup, target).ConfigureAwait(false);
            throw;
        }

        try
        {
            await delete(backup).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The new file is in place; the leftover goes with the next upload.
        }
    }
}
