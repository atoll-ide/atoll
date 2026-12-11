using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WordPressPlugin.Core;

/// <summary>One finding of PHP_CodeSniffer: 1-based line and column (columns count a tab as the ruleset's tab width).</summary>
public sealed record PhpcsMessage(int Line, int Column, bool IsError, string Message, string Source, bool Fixable);

/// <summary>The JSON report of PHP_CodeSniffer (--report=json).</summary>
public static class PhpcsReport
{
    /// <summary>The findings of the one file in the report; null when the text is not a report (PHPCS failed).</summary>
    public static IReadOnlyList<PhpcsMessage>? Parse(string json)
    {
        // Notices of PHP itself may come before the report on the same output.
        var start = json.IndexOf("{\"totals\"", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json.AsMemory(start));
            if (!document.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var list = new List<PhpcsMessage>();
            foreach (var file in files.EnumerateObject())
            {
                if (!file.Value.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var m in messages.EnumerateArray())
                {
                    list.Add(new PhpcsMessage(
                        Int(m, "line"), Int(m, "column"),
                        !(m.TryGetProperty("type", out var type) && type.GetString() is "WARNING"),
                        m.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "",
                        m.TryGetProperty("source", out var source) ? source.GetString() ?? "" : "",
                        m.TryGetProperty("fixable", out var fixable) && fixable.ValueKind == JsonValueKind.True));
                }
            }

            return list;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The character index in <paramref name="line"/> of PHPCS's <paramref name="column"/>: PHPCS counts a tab
    /// as reaching the next multiple of <paramref name="tabWidth"/> (WordPress sets 4), the editor as one character.
    /// </summary>
    public static int CharacterOf(string line, int column, int tabWidth)
    {
        if (tabWidth <= 0 || !line.Contains('\t'))
        {
            return Math.Clamp(column - 1, 0, line.Length);
        }

        var visual = 1;
        for (var i = 0; i < line.Length; i++)
        {
            if (visual >= column)
            {
                return i;
            }

            visual = line[i] == '\t' ? visual + tabWidth - (visual - 1) % tabWidth : visual + 1;
        }

        return line.Length;
    }

    /// <summary>How long the marked part is from <paramref name="start"/>: the word or symbol run there, at least one character.</summary>
    public static int LengthAt(string line, int start)
    {
        if (start >= line.Length)
        {
            return 0;
        }

        static bool Word(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
        var end = start;
        if (Word(line[start]))
        {
            while (end < line.Length && Word(line[end]))
            {
                end++;
            }
        }
        else
        {
            while (end < line.Length && !char.IsWhiteSpace(line[end]) && !Word(line[end]))
            {
                end++;
            }
        }

        return Math.Max(1, end - start);
    }

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 1;
}
