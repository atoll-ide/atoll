using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Atoll.Core.Editing;

/// <summary>A place in an inserted snippet the user jumps to with Tab.</summary>
public sealed record SnippetTabStop(int Index, int Offset, int Length);

/// <summary>Snippet text ready to insert, with its tab stops in jump order ($1, $2... then $0).</summary>
public sealed record ParsedSnippet(string Text, IReadOnlyList<SnippetTabStop> TabStops);

/// <summary>
/// Expands VS Code snippet bodies: tab stops <c>$1</c>, <c>${1}</c>, placeholders <c>${1:text}</c>
/// (also nested), choices <c>${1|a,b|}</c> (the first one is inserted), the final position <c>$0</c>,
/// variables <c>$TM_FILENAME</c> / <c>${CURRENT_YEAR}</c> / <c>${NAME:default}</c>, and escapes
/// <c>\$ \} \\</c>. New lines get the indentation of the line the snippet goes into, tabs become one
/// indentation level of the file. Regex transformations are not supported (the text is kept as is).
/// </summary>
public static class SnippetParser
{
    public static ParsedSnippet Parse(string body, string newLine = "\n", string lineIndent = "", string indentUnit = "\t",
        Func<string, string?>? variables = null)
    {
        var context = new Context(body, newLine, lineIndent, indentUnit, variables ?? (_ => null));
        var i = 0;
        context.ParseInto(ref i, context.Output, stopAtBrace: false);

        var stops = context.Stops.Values
            .OrderBy(s => s.Index == 0 ? int.MaxValue : s.Index)
            .ToList();
        return new ParsedSnippet(context.Output.ToString(), stops);
    }

    private sealed class Context
    {
        private readonly string _s;
        private readonly string _newLine;
        private readonly string _lineIndent;
        private readonly string _indentUnit;
        private readonly Func<string, string?> _variables;

        public Context(string s, string newLine, string lineIndent, string indentUnit, Func<string, string?> variables)
        {
            _s = s;
            _newLine = newLine;
            _lineIndent = lineIndent;
            _indentUnit = indentUnit;
            _variables = variables;
        }

        public StringBuilder Output { get; } = new();

        /// <summary>First occurrence of each index wins; later ones are just text.</summary>
        public Dictionary<int, SnippetTabStop> Stops { get; } = new();

        public void ParseInto(ref int i, StringBuilder sb, bool stopAtBrace)
        {
            while (i < _s.Length)
            {
                var c = _s[i];
                if (stopAtBrace && c == '}')
                {
                    return;
                }

                if (c == '\\' && i + 1 < _s.Length && _s[i + 1] is '$' or '}' or '\\')
                {
                    sb.Append(_s[i + 1]);
                    i += 2;
                    continue;
                }

                if (c == '$' && TryParseDollar(ref i, sb))
                {
                    continue;
                }

                switch (c)
                {
                    case '\r':
                        break; // "\r\n" in a body: the "\n" makes the line break
                    case '\n':
                        sb.Append(_newLine).Append(_lineIndent);
                        break;
                    case '\t':
                        sb.Append(_indentUnit);
                        break;
                    default:
                        sb.Append(c);
                        break;
                }

                i++;
            }
        }

        private bool TryParseDollar(ref int i, StringBuilder sb)
        {
            var j = i + 1;
            if (j >= _s.Length)
            {
                return false;
            }

            if (char.IsDigit(_s[j]))
            {
                var index = ReadNumber(ref j);
                AddStopOrCopy(index, sb);
                i = j;
                return true;
            }

            if (IsNameStart(_s[j]))
            {
                var name = ReadName(ref j);
                sb.Append(_variables(name) ?? "");
                i = j;
                return true;
            }

            if (_s[j] != '{' || j + 1 >= _s.Length)
            {
                return false;
            }

            var k = j + 1;
            if (char.IsDigit(_s[k]))
            {
                var index = ReadNumber(ref k);
                if (k >= _s.Length)
                {
                    return false;
                }

                if (_s[k] == '}')
                {
                    AddStopOrCopy(index, sb);
                    i = k + 1;
                    return true;
                }

                if (_s[k] == ':')
                {
                    var start = sb.Length;
                    k++;
                    ParseInto(ref k, sb, stopAtBrace: true);
                    AddStop(index, start, sb.Length - start, sb);
                    i = Math.Min(k + 1, _s.Length); // skip "}"
                    return true;
                }

                if (_s[k] == '|')
                {
                    var end = _s.IndexOf("|}", k + 1, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        return false;
                    }

                    var first = _s[(k + 1)..end].Split(',')[0];
                    var start = sb.Length;
                    sb.Append(first);
                    AddStop(index, start, first.Length, sb);
                    i = end + 2;
                    return true;
                }

                return false;
            }

            if (IsNameStart(_s[k]))
            {
                var name = ReadName(ref k);
                if (k >= _s.Length)
                {
                    return false;
                }

                if (_s[k] == '}')
                {
                    sb.Append(_variables(name) ?? "");
                    i = k + 1;
                    return true;
                }

                if (_s[k] == ':')
                {
                    // ${NAME:default}: the default is used only when the variable has no value.
                    var value = _variables(name);
                    k++;
                    if (value is not null)
                    {
                        // Parse the default only to find its end; its tab stops are not recorded
                        // because they do not go into the output.
                        ParseInto(ref k, new StringBuilder(), stopAtBrace: true);
                        sb.Append(value);
                    }
                    else
                    {
                        ParseInto(ref k, sb, stopAtBrace: true);
                    }

                    i = Math.Min(k + 1, _s.Length);
                    return true;
                }

                // ${NAME/regex/format/} and other forms: keep the text as it is.
                return false;
            }

            return false;
        }

        /// <summary>
        /// A bare <c>$1</c>: the first time it is an empty tab stop; when the index already has a
        /// placeholder, its text is repeated here (a one-time copy, not a live mirror).
        /// </summary>
        private void AddStopOrCopy(int index, StringBuilder sb)
        {
            if (Stops.TryGetValue(index, out var existing))
            {
                sb.Append(Output.ToString(existing.Offset, existing.Length));
                return;
            }

            AddStop(index, sb.Length, 0, sb);
        }

        private void AddStop(int index, int offset, int length, StringBuilder sb)
        {
            // Stops are only recorded for the real output (not for discarded variable defaults).
            if (ReferenceEquals(sb, Output) && !Stops.ContainsKey(index))
            {
                Stops[index] = new SnippetTabStop(index, offset, length);
            }
        }

        private int ReadNumber(ref int j)
        {
            var start = j;
            while (j < _s.Length && char.IsDigit(_s[j]))
            {
                j++;
            }

            return int.Parse(_s.AsSpan(start, j - start));
        }

        private string ReadName(ref int j)
        {
            var start = j;
            while (j < _s.Length && (char.IsLetterOrDigit(_s[j]) || _s[j] == '_'))
            {
                j++;
            }

            return _s[start..j];
        }

        private static bool IsNameStart(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';
    }
}

/// <summary>Values of the VS Code snippet variables the IDE knows.</summary>
public static class SnippetVariables
{
    public static Func<string, string?> ForFile(string? path, DateTime now) => name => name switch
    {
        "TM_FILENAME" => path is null ? null : Path.GetFileName(path),
        "TM_FILENAME_BASE" => path is null ? null : Path.GetFileNameWithoutExtension(path),
        "TM_DIRECTORY" => path is null ? null : Path.GetDirectoryName(path),
        "TM_FILEPATH" => path,
        "TM_SELECTED_TEXT" => "",
        "CURRENT_YEAR" => now.ToString("yyyy"),
        "CURRENT_YEAR_SHORT" => now.ToString("yy"),
        "CURRENT_MONTH" => now.ToString("MM"),
        "CURRENT_DATE" => now.ToString("dd"),
        "CURRENT_HOUR" => now.ToString("HH"),
        "CURRENT_MINUTE" => now.ToString("mm"),
        "CURRENT_SECOND" => now.ToString("ss"),
        "UUID" => Guid.NewGuid().ToString(),
        _ => null,
    };
}
