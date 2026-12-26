using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Atoll.Core.Files;

namespace Atoll.Core.Search;

public sealed record SearchOptions(string Query, bool MatchCase = false, bool WholeWord = false, bool UseRegex = false);

/// <summary>One match. Line and column are 1-based, like in the editor's status bar.</summary>
public sealed record SearchMatch(string FilePath, int Line, int Column, int Length, string LineText);

public sealed record SearchSummary(IReadOnlyList<SearchMatch> Matches, int FilesSearched, int FilesWithMatches, bool Truncated);

/// <summary>Find and replace across files. Reads files with their real encoding and skips binary and huge files.</summary>
public static class TextSearch
{
    /// <summary>Files larger than this are skipped: searching them would be slow and they are rarely source code.</summary>
    public const long MaxFileSize = 5L * 1024 * 1024;

    public const int DefaultMaxMatches = 5_000;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Builds the regex for the options. Throws <see cref="ArgumentException"/> for an invalid pattern.</summary>
    public static Regex BuildRegex(SearchOptions options)
    {
        var pattern = options.UseRegex ? options.Query : Regex.Escape(options.Query);
        if (options.WholeWord)
        {
            pattern = $@"\b(?:{pattern})\b";
        }

        var flags = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!options.MatchCase)
        {
            flags |= RegexOptions.IgnoreCase;
        }

        return new Regex(pattern, flags, RegexTimeout);
    }

    /// <summary>Finds all matches in one text. Matches spanning several lines are reported at their first line.</summary>
    public static List<SearchMatch> FindInText(string filePath, string text, Regex regex, int maxMatches = int.MaxValue)
    {
        var result = new List<SearchMatch>();
        if (text.Length == 0)
        {
            return result;
        }

        var lineStarts = LineStarts(text);
        foreach (Match match in regex.Matches(text))
        {
            if (match.Length == 0)
            {
                continue; // patterns like "^" or "a*" match empty strings everywhere
            }

            var lineIndex = FindLine(lineStarts, match.Index);
            var lineStart = lineStarts[lineIndex];
            var lineEnd = lineIndex + 1 < lineStarts.Count ? lineStarts[lineIndex + 1] : text.Length;
            var lineText = text[lineStart..lineEnd].TrimEnd('\r', '\n');
            var length = Math.Min(match.Length, Math.Max(0, lineText.Length - (match.Index - lineStart)));

            result.Add(new SearchMatch(filePath, lineIndex + 1, match.Index - lineStart + 1, length, lineText));
            if (result.Count >= maxMatches)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// Searches files. <paramref name="openTexts"/> gives the current text of files open in the editor
    /// (including unsaved changes); for them the disk is not read.
    /// </summary>
    public static SearchSummary FindInFiles(
        IEnumerable<string> files,
        SearchOptions options,
        IReadOnlyDictionary<string, string>? openTexts = null,
        int maxMatches = DefaultMaxMatches,
        CancellationToken cancellationToken = default)
    {
        var regex = BuildRegex(options);
        var matches = new List<SearchMatch>();
        int searched = 0, withMatches = 0;

        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var text = openTexts is not null && openTexts.TryGetValue(path, out var open) ? open : TryReadText(path);
            if (text is null)
            {
                continue;
            }

            searched++;
            var found = FindInText(path, text, regex, maxMatches - matches.Count);
            if (found.Count > 0)
            {
                withMatches++;
                matches.AddRange(found);
                if (matches.Count >= maxMatches)
                {
                    return new SearchSummary(matches, searched, withMatches, Truncated: true);
                }
            }
        }

        return new SearchSummary(matches, searched, withMatches, Truncated: false);
    }

    /// <summary>
    /// Replaces all matches in a text. With a regex, "$1" and "${name}" refer to groups;
    /// without a regex the replacement is taken literally.
    /// </summary>
    public static (string Text, int Count) ReplaceInText(string text, SearchOptions options, string replacement)
    {
        var regex = BuildRegex(options);
        var count = 0;
        var literal = !options.UseRegex;
        var result = regex.Replace(text, match =>
        {
            if (match.Length == 0)
            {
                return match.Value;
            }

            count++;
            return literal ? replacement : match.Result(replacement);
        });
        return (result, count);
    }

    /// <summary>Replaces in a file on disk, keeping its encoding and line endings. Returns the number of replacements.</summary>
    /// <param name="replaced">Gets the file's bytes before and after a replacement was written.</param>
    public static int ReplaceInFile(string path, SearchOptions options, string replacement, Action<byte[], byte[]>? replaced = null)
    {
        var before = File.ReadAllBytes(path);
        var content = TextFile.Decode(before);
        var (text, count) = ReplaceInText(content.Text, options, replacement);
        if (count > 0)
        {
            var after = TextFile.Encode(text, content.Format);
            TextFile.Save(path, after);
            replaced?.Invoke(before, after);
        }

        return count;
    }

    /// <summary>Reads a text file, or returns null for binary, huge or unreadable files.</summary>
    public static string? TryReadText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileSize)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(path);
            if (LooksBinary(bytes))
            {
                return null;
            }

            return TextFile.Decode(bytes).Text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A file is binary if its start contains a zero byte, except for UTF-16 files
    /// (they have zero bytes in every other position but start with a byte order mark).
    /// </summary>
    public static bool LooksBinary(byte[] bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            return false;
        }

        var limit = Math.Min(bytes.Length, 8000);
        for (var i = 0; i < limit; i++)
        {
            if (bytes[i] == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    private static int FindLine(List<int> lineStarts, int offset)
    {
        var index = lineStarts.BinarySearch(offset);
        return index >= 0 ? index : ~index - 1;
    }
}
