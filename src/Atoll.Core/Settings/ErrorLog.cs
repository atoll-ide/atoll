using System;
using System.Collections.Generic;
using System.IO;

namespace Atoll.Core.Settings;

/// <summary>
/// Errors the IDE survived (an exception in drawing, an event handler) written to
/// %APPDATA%\Atoll\logs\errors.log, so a rare failure can be investigated later.
/// The same error is written once a minute at most; the file is kept under 1 MB.
/// </summary>
public sealed class ErrorLog
{
    private const long MaxSize = 1024 * 1024;
    private static readonly TimeSpan Repeat = TimeSpan.FromMinutes(1);

    private readonly string _path;
    private readonly Dictionary<string, DateTime> _lastWritten = new();
    private readonly Queue<DateTime> _recent = new();

    public ErrorLog(string? path = null)
    {
        _path = path ?? Path.Combine(SettingsStore.Folder, "logs", "errors.log");
    }

    public string FilePath => _path;

    /// <summary>
    /// Records an error. Returns false when errors come too fast (more than <paramref name="stormLimit"/> in
    /// <paramref name="stormWindow"/>): something is broken for good and the IDE should not keep going.
    /// </summary>
    public bool Record(Exception exception, string context, DateTime now, int stormLimit = 100, TimeSpan? stormWindow = null)
    {
        var window = stormWindow ?? TimeSpan.FromSeconds(10);
        _recent.Enqueue(now);
        while (_recent.Count > 0 && now - _recent.Peek() > window)
        {
            _recent.Dequeue();
        }

        var key = exception.GetType().FullName + "|" + exception.StackTrace;
        if (!_lastWritten.TryGetValue(key, out var last) || now - last >= Repeat)
        {
            _lastWritten[key] = now;
            Write($"{now:yyyy-MM-dd HH:mm:ss} {context}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }

        return _recent.Count <= stormLimit;
    }

    private void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (File.Exists(_path) && new FileInfo(_path).Length > MaxSize)
            {
                File.Move(_path, _path + ".old", overwrite: true);
            }

            File.AppendAllText(_path, text);
        }
        catch (IOException)
        {
            // Logging must never be the next failure.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
