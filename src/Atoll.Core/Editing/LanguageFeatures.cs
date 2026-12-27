using System;
using System.Collections.Generic;
using System.Linq;

namespace Atoll.Core.Editing;

// Data of the language features shared by all languages (formatting, rename, symbols, folding...),
// as language servers give it: zero-based lines and UTF-16 characters. Plain records, testable
// without the editor; the interfaces that provide them are in Atoll.Sdk (ILanguageFeatures).

/// <summary>Replace a range of a file with new text.</summary>
[PluginApi]
public sealed record FileTextEdit(string FilePath, int StartLine, int StartCharacter, int EndLine, int EndCharacter, string NewText);

/// <summary>Edits in one or more files (a rename, a quick fix, formatting).</summary>
[PluginApi]
public sealed record WorkspaceEdit(IReadOnlyList<FileTextEdit> Edits)
{
    public static readonly WorkspaceEdit Empty = new(Array.Empty<FileTextEdit>());

    public IReadOnlyList<string> Files =>
        Edits.Select(e => e.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>LSP SymbolKind (same numbers).</summary>
[PluginApi]
public enum SymbolKind
{
    File = 1, Module, Namespace, Package, Class, Method, Property, Field, Constructor, Enum, Interface, Function,
    Variable, Constant, String, Number, Boolean, Array, Object, Key, Null, EnumMember, Struct, Event, Operator,
    TypeParameter,
}

/// <summary>A symbol of a file (class, method...) with what it contains; Name* is where its name is.</summary>
[PluginApi]
public sealed record DocumentSymbolInfo(
    string Name,
    string? Detail,
    SymbolKind Kind,
    int StartLine,
    int StartCharacter,
    int EndLine,
    int EndCharacter,
    int NameLine,
    int NameCharacter,
    IReadOnlyList<DocumentSymbolInfo> Children)
{
    public bool Contains(int line, int character) =>
        (line > StartLine || (line == StartLine && character >= StartCharacter)) &&
        (line < EndLine || (line == EndLine && character <= EndCharacter));
}

/// <summary>A symbol found in the whole project.</summary>
[PluginApi]
public sealed record WorkspaceSymbolInfo(string Name, string? Container, SymbolKind Kind, string FilePath, int Line, int Character);

/// <summary>Lines that can be folded: <see cref="StartLine"/> stays visible, the rest up to <see cref="EndLine"/> hides.</summary>
[PluginApi]
public sealed record FoldingRangeInfo(int StartLine, int EndLine, string? Kind = null);

public static class TextEdits
{
    /// <summary>Offsets where lines start ("\r\n", "\n" or "\r" end a line).</summary>
    public static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                starts.Add(i + 1);
            }
            else if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts.ToArray();
    }

    /// <summary>Line/character → offset, clamped to the text (past the end of a line → its end).</summary>
    public static int Offset(string text, int[] lineStarts, int line, int character)
    {
        if (line < 0)
        {
            return 0;
        }

        if (line >= lineStarts.Length)
        {
            return text.Length;
        }

        var start = lineStarts[line];
        var end = line + 1 < lineStarts.Length ? lineStarts[line + 1] : text.Length;
        while (end > start && text[end - 1] is '\n' or '\r')
        {
            end--;
        }

        return Math.Min(start + Math.Max(0, character), end);
    }

    /// <summary>
    /// The edits of one file as offset ranges of <paramref name="text"/>, from the last to the first
    /// (applying them in this order keeps the earlier offsets valid). Edits that overlap an edit
    /// after them are dropped, as LSP does not allow them.
    /// </summary>
    public static List<(int Start, int End, string Text)> ToRanges(string text, IEnumerable<FileTextEdit> edits)
    {
        var starts = LineStarts(text);
        var ranges = edits
            .Select((e, index) =>
            {
                var start = Offset(text, starts, e.StartLine, e.StartCharacter);
                var end = Math.Max(start, Offset(text, starts, e.EndLine, e.EndCharacter));
                return (Start: start, End: end, Text: e.NewText, Index: index);
            })
            // Same start: keep the server's order (inserts at one place come out in order).
            .OrderByDescending(r => r.Start).ThenByDescending(r => r.Index)
            .ToList();

        var result = new List<(int, int, string)>();
        var limit = int.MaxValue;
        foreach (var r in ranges)
        {
            if (r.End > limit)
            {
                continue;
            }

            result.Add((r.Start, r.End, r.Text));
            limit = r.Start;
        }

        return result;
    }

    /// <summary>
    /// The part of a replacement that really changes: the common start and end of the old and new
    /// text are left alone (a formatter that rewrites a whole block usually changes a few spaces).
    /// </summary>
    public static (int Start, int End, string Text) Narrow(string text, int start, int end, string newText)
    {
        var prefix = 0;
        var oldLength = end - start;
        while (prefix < oldLength && prefix < newText.Length && text[start + prefix] == newText[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < oldLength - prefix && suffix < newText.Length - prefix
               && text[end - 1 - suffix] == newText[newText.Length - 1 - suffix])
        {
            suffix++;
        }

        return (start + prefix, end - suffix, newText.Substring(prefix, newText.Length - prefix - suffix));
    }

    /// <summary>The text with the edits applied.</summary>
    public static string Apply(string text, IEnumerable<FileTextEdit> edits)
    {
        var builder = new System.Text.StringBuilder(text);
        foreach (var (start, end, newText) in ToRanges(text, edits))
        {
            builder.Remove(start, end - start).Insert(start, newText);
        }

        return builder.ToString();
    }
}

public static class SymbolOutline
{
    /// <summary>The symbols around a position, outermost first (for the breadcrumbs).</summary>
    public static List<DocumentSymbolInfo> PathAt(IReadOnlyList<DocumentSymbolInfo> symbols, int line, int character)
    {
        var path = new List<DocumentSymbolInfo>();
        var level = symbols;
        while (true)
        {
            // The innermost match: of overlapping siblings take the smallest one.
            var hit = level.Where(s => s.Contains(line, character))
                .OrderBy(s => s.EndLine - s.StartLine)
                .FirstOrDefault();
            if (hit is null)
            {
                return path;
            }

            path.Add(hit);
            level = hit.Children;
        }
    }

    /// <summary>All symbols in document order with their depth (for the "@" list).</summary>
    public static List<(DocumentSymbolInfo Symbol, int Depth)> Flatten(IReadOnlyList<DocumentSymbolInfo> symbols)
    {
        var list = new List<(DocumentSymbolInfo, int)>();
        Add(symbols, 0);
        return list;

        void Add(IReadOnlyList<DocumentSymbolInfo> level, int depth)
        {
            foreach (var symbol in level.OrderBy(s => s.StartLine).ThenBy(s => s.StartCharacter))
            {
                list.Add((symbol, depth));
                Add(symbol.Children, depth + 1);
            }
        }
    }

    /// <summary>
    /// Flat symbols (LSP SymbolInformation: each with its range and container name) nested by their
    /// ranges: a method inside a class's range becomes its child.
    /// </summary>
    public static List<DocumentSymbolInfo> Nest(IEnumerable<DocumentSymbolInfo> flat)
    {
        var sorted = flat
            .OrderBy(s => s.StartLine).ThenBy(s => s.StartCharacter)
            .ThenByDescending(s => s.EndLine).ThenByDescending(s => s.EndCharacter)
            .ToList();

        var roots = new List<Node>();
        var stack = new List<Node>();
        foreach (var symbol in sorted)
        {
            while (stack.Count > 0 && !Inside(symbol, stack[^1].Symbol))
            {
                stack.RemoveAt(stack.Count - 1);
            }

            var node = new Node(symbol);
            (stack.Count > 0 ? stack[^1].Children : roots).Add(node);
            stack.Add(node);
        }

        return roots.Select(Build).ToList();

        static DocumentSymbolInfo Build(Node node) => node.Symbol with { Children = node.Children.Select(Build).ToList() };

        static bool Inside(DocumentSymbolInfo inner, DocumentSymbolInfo outer) =>
            outer.Contains(inner.StartLine, inner.StartCharacter) && outer.Contains(inner.EndLine, inner.EndCharacter)
            && !(outer.StartLine == inner.StartLine && outer.StartCharacter == inner.StartCharacter
                 && outer.EndLine == inner.EndLine && outer.EndCharacter == inner.EndCharacter);
    }

    private sealed record Node(DocumentSymbolInfo Symbol)
    {
        public List<Node> Children { get; } = new();
    }
}

public static class IndentFolding
{
    /// <summary>
    /// Folding without a language server: a line folds the lines after it that are indented deeper
    /// (blank lines inside belong to the block, blank lines at its end do not). Also "#region" /
    /// "// #region" ... "#endregion" pairs.
    /// </summary>
    public static List<FoldingRangeInfo> Compute(string text, int tabSize = 4, int maxRanges = 5000)
    {
        var lines = text.Split('\n');
        var indents = new int[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            indents[i] = IndentOf(lines[i].TrimEnd('\r'), tabSize);
        }

        var result = new List<FoldingRangeInfo>();
        // Open blocks: (start line, its indent).
        var open = new Stack<(int Line, int Indent)>();
        var lastNonBlank = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (indents[i] < 0)
            {
                continue; // blank
            }

            while (open.Count > 0 && indents[i] <= open.Peek().Indent)
            {
                var (start, _) = open.Pop();
                if (lastNonBlank > start)
                {
                    result.Add(new FoldingRangeInfo(start, lastNonBlank));
                }
            }

            open.Push((i, indents[i]));
            lastNonBlank = i;
        }

        while (open.Count > 0)
        {
            var (start, _) = open.Pop();
            if (lastNonBlank > start)
            {
                result.Add(new FoldingRangeInfo(start, lastNonBlank));
            }
        }

        AddRegions(lines, result);
        return result
            .OrderBy(r => r.StartLine).ThenByDescending(r => r.EndLine)
            .Take(maxRanges)
            .ToList();
    }

    /// <summary>"#region", "// #region", "//region", "<!-- #region -->", "/* #region */" and their "endregion".</summary>
    private static readonly System.Text.RegularExpressions.Regex RegionMarker = new(
        @"^\s*(?:#|//\s*#?|<!--\s*#?|/\*\s*#?)\s*(end)?region(?![A-Za-z0-9_])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static void AddRegions(string[] lines, List<FoldingRangeInfo> result)
    {
        var starts = new Stack<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            var match = RegionMarker.Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            if (!match.Groups[1].Success)
            {
                starts.Push(i);
            }
            else if (starts.Count > 0)
            {
                var start = starts.Pop();
                if (i > start)
                {
                    result.Add(new FoldingRangeInfo(start, i, "region"));
                }
            }
        }
    }

    /// <summary>Width of the leading whitespace (tabs to the next stop); -1 for a blank line.</summary>
    private static int IndentOf(string line, int tabSize)
    {
        var width = 0;
        foreach (var c in line)
        {
            if (c == ' ')
            {
                width++;
            }
            else if (c == '\t')
            {
                width += tabSize - (width % tabSize);
            }
            else
            {
                return width;
            }
        }

        return -1;
    }
}
