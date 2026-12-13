using System;
using System.IO;

namespace Atoll.Core.Files;

/// <summary>
/// When a file was last written and how long it is: enough to tell that someone else (a terminal, an AI
/// agent, another editor) changed it since the IDE read or saved it, without reading it again.
/// </summary>
public readonly record struct FileStamp(DateTime LastWriteUtc, long Length)
{
    /// <summary>The file's stamp now, or null when it is not there (or cannot be read).</summary>
    public static FileStamp? Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>The smallest replacement that turns one text into another: the part between their common start and end.</summary>
public static class TextChange
{
    /// <summary>
    /// Where <paramref name="before"/> and <paramref name="after"/> differ: replacing <c>Length</c> characters at
    /// <c>Offset</c> of <paramref name="before"/> with <c>Text</c> gives <paramref name="after"/>. Keeping the rest
    /// untouched keeps the caret, the folds and the scroll position where they were.
    /// </summary>
    public static (int Offset, int Length, string Text) Between(string before, string after)
    {
        var max = Math.Min(before.Length, after.Length);
        var start = 0;
        while (start < max && before[start] == after[start])
        {
            start++;
        }

        var end = 0;
        while (end < max - start && before[before.Length - 1 - end] == after[after.Length - 1 - end])
        {
            end++;
        }

        // Do not split a "\r\n" pair or a surrogate pair at either edge.
        while (start > 0 && (char.IsHighSurrogate(before[start - 1]) || before[start - 1] == '\r'))
        {
            start--;
        }

        while (end > 0 && (char.IsLowSurrogate(before[before.Length - end]) || before[before.Length - end] == '\n'))
        {
            end--;
        }

        return (start, before.Length - start - end, after.Substring(start, after.Length - start - end));
    }
}
