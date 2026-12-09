using System;
using System.Collections.Generic;
using System.IO;

namespace Atoll.Core.Files;

/// <summary>A CSV/TSV file read as a table: the rows (the first one is shown as the header) and whether it was cut off.</summary>
public sealed record DelimitedTable(IReadOnlyList<string[]> Rows, char Delimiter, bool Truncated, int Columns)
{
    /// <summary>The zero-based line of the file each row starts on (a quoted field may span lines).</summary>
    public IReadOnlyList<int> RowLines { get; init; } = [];
}

/// <summary>
/// CSV and TSV by RFC 4180: fields in double quotes may hold the delimiter, line breaks and doubled quotes ("");
/// rows end with LF or CRLF. The delimiter of a .csv is guessed from its first line — a comma, or a semicolon as
/// spreadsheets in many locales save it, or a tab; .tsv is tab-separated.
/// </summary>
public static class DelimitedText
{
    public static bool IsDelimited(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".tsv" or ".tab";

    /// <summary>The delimiter of a file: tab for .tsv/.tab; for .csv the one of , ; tab that occurs most in its first line outside quotes.</summary>
    public static char DelimiterFor(string path, string text)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".tsv" or ".tab")
        {
            return '\t';
        }

        int commas = 0, semicolons = 0, tabs = 0;
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted)
            {
                if (c is '\n' or '\r')
                {
                    break;
                }

                if (c == ',') commas++;
                else if (c == ';') semicolons++;
                else if (c == '\t') tabs++;
            }
        }

        return semicolons > commas && semicolons >= tabs ? ';' : tabs > commas ? '\t' : ',';
    }

    /// <summary>Reads at most <paramref name="maxRows"/> rows; the rest is left out and <see cref="DelimitedTable.Truncated"/> says so.</summary>
    public static DelimitedTable Parse(string text, char delimiter, int maxRows = 100_000)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;
        var columns = 0;
        var i = 0;
        var truncated = false;
        var lines = new List<int>();
        var line = 0;
        var rowStart = 0;

        void EndField()
        {
            fields.Add(field.ToString());
            field.Clear();
        }

        void EndRow()
        {
            EndField();
            columns = Math.Max(columns, fields.Count);
            rows.Add(fields.ToArray());
            lines.Add(rowStart);
            fields.Clear();
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                        continue;
                    }

                    quoted = false;
                }
                else
                {
                    field.Append(c);
                    if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
                    {
                        line++;
                    }
                }

                i++;
                continue;
            }

            if (c == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (c == delimiter)
            {
                EndField();
            }
            else if (c is '\n' or '\r')
            {
                EndRow();
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                line++;
                rowStart = line;

                if (rows.Count >= maxRows)
                {
                    truncated = i + 1 < text.Length;
                    break;
                }
            }
            else
            {
                field.Append(c);
            }

            i++;
        }

        if (!truncated && (field.Length > 0 || fields.Count > 0))
        {
            EndRow(); // the last row without a line break
        }

        return new DelimitedTable(rows, delimiter, truncated, columns) { RowLines = lines };
    }
}
