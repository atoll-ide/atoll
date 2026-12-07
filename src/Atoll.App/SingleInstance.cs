using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Settings;

namespace Atoll.App;

/// <summary>
/// One IDE per data folder. A second start ("Open in Atoll" in Explorer, <c>atoll .</c> in a terminal, the shortcut)
/// hands its paths to the running IDE and exits: two copies would overwrite each other's settings.json.
/// The first start owns a mutex and listens on a named pipe; both are only for the current user
/// (<see cref="PipeOptions.CurrentUserOnly"/>, a "Local\" mutex) and are named after the data folder, so a test
/// profile (ATOLL_DATA_DIR) runs on its own.
/// </summary>
internal static class SingleInstance
{
    private static Mutex? _mutex;

    private static string Name
    {
        get
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(SettingsStore.Folder.ToLowerInvariant()));
            return "atoll-" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }
    }

    /// <summary>
    /// True when this process is the IDE; false when another one is running and has taken the paths
    /// (this process should exit then).
    /// </summary>
    public static bool Claim(IReadOnlyList<string> paths)
    {
        _mutex = new Mutex(initiallyOwned: true, @"Local\" + Name, out var createdNew);
        if (createdNew)
        {
            return true;
        }

        // The first one may still be starting: give it a few seconds to open its pipe.
        if (HandOff(paths, TimeSpan.FromSeconds(5)))
        {
            return false;
        }

        return true; // it does not answer (hung or closing): run anyway rather than do nothing
    }

    private static bool HandOff(IReadOnlyList<string> paths, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect((int)timeout.TotalMilliseconds);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            foreach (var path in paths)
            {
                writer.WriteLine(path);
            }

            writer.WriteLine(); // end of the list
            writer.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Receives the paths of later starts (an empty list: just show the window) until cancelled.</summary>
    public static async Task ListenAsync(Action<IReadOnlyList<string>> received, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancel);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var paths = new List<string>();
                while (await reader.ReadLineAsync(cancel) is { Length: > 0 } line && paths.Count < 100)
                {
                    paths.Add(line);
                }

                received(paths);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // A client that went away mid-message: wait for the next one.
            }
        }
    }
}
