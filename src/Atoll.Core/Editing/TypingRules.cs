using System;
using System.Linq;
using Atoll.Core.Languages;

namespace Atoll.Core.Editing;

/// <summary>What the editor does with a typed character.</summary>
public enum TypeAction
{
    /// <summary>Insert the character as usual.</summary>
    Default,

    /// <summary>Insert the character and its closing pair, caret between them: ( → (|)</summary>
    InsertPair,

    /// <summary>The same closing character is right after the caret: just step over it.</summary>
    Overtype,

    /// <summary>Text is selected: put the pair around it: abc → (abc)</summary>
    WrapSelection,
}

/// <summary>Result of Enter: text to put at the caret, where the caret goes, how many characters after the caret it replaces.</summary>
public readonly record struct EnterEdit(string Insert, int CaretOffset, int RemoveAfter);

/// <summary>
/// Typing help: auto-closing brackets and quotes, wrapping a selection, smart indentation on Enter
/// and when typing a closing bracket. What counts as a pair and what Enter does comes from the
/// language's <see cref="LanguageConfiguration"/> (<see cref="LanguageConfiguration.Default"/> when
/// none is given). Pure functions over the text around the caret, so they are easy to test; the
/// editor applies the result.
/// </summary>
public static class TypingRules
{
    /// <summary>Closing text of a one-character auto-closing pair, or null.</summary>
    public static string? ClosingFor(char c, LanguageConfiguration? config = null) =>
        SinglePair(c, config ?? LanguageConfiguration.Default)?.Close;

    /// <summary>Closing text when <paramref name="c"/> is typed with a selection, or null.</summary>
    public static string? SurroundingFor(char c, LanguageConfiguration? config = null)
    {
        foreach (var (open, close) in (config ?? LanguageConfiguration.Default).SurroundingPairs)
        {
            if (open.Length == 1 && open[0] == c)
            {
                return close;
            }
        }

        return null;
    }

    /// <summary>A one-character closing bracket ("}" but not "-->").</summary>
    public static bool IsCloser(char c, LanguageConfiguration? config = null) =>
        (config ?? LanguageConfiguration.Default).Brackets.Any(b => b.Close.Length == 1 && b.Close[0] == c);

    /// <param name="prev">Character before the caret; '\0' at the start of a line or document.</param>
    /// <param name="next">Character after the caret; '\0' at the end of a line or document.</param>
    /// <param name="inString">The caret is inside a string (pairs with "notIn": ["string"] are not closed).</param>
    /// <param name="inComment">The caret is inside a comment.</param>
    public static TypeAction OnType(char typed, char prev, char next, bool hasSelection,
        LanguageConfiguration? config = null, bool inString = false, bool inComment = false)
    {
        config ??= LanguageConfiguration.Default;

        if (hasSelection)
        {
            return SurroundingFor(typed, config) is not null ? TypeAction.WrapSelection : TypeAction.Default;
        }

        var pair = SinglePair(typed, config);
        if (pair is null || pair.Open != pair.Close)
        {
            // A closing character right before the same one: step over it.
            if (next == typed && IsClosingChar(typed, config))
            {
                return TypeAction.Overtype;
            }

            if (pair is null)
            {
                return TypeAction.Default;
            }
        }
        else
        {
            // A quote: step over the closing one, no pair inside a word.
            if (next == typed)
            {
                return TypeAction.Overtype;
            }

            // don't, it's; a third quote of '''; an escaped quote \" — no pair.
            if (char.IsLetterOrDigit(prev) || prev == typed || prev == '\\' || prev == '_')
            {
                return TypeAction.Default;
            }
        }

        if (!Allowed(pair, inString, inComment))
        {
            return TypeAction.Default;
        }

        return CanPairBefore(next, config) ? TypeAction.InsertPair : TypeAction.Default;
    }

    /// <summary>
    /// Pairs whose opening is longer than one character: "/**" → " */" in TypeScript, "&lt;!--" → "--&gt;"
    /// in HTML, f" → " in Python. Returns the text to put after the caret when the typed character
    /// completes such an opening, or null.
    /// </summary>
    public static string? LongPairClose(string lineBeforeCaret, char typed, char next, LanguageConfiguration? config = null,
        bool inString = false, bool inComment = false)
    {
        config ??= LanguageConfiguration.Default;
        if (!CanPairBefore(next, config))
        {
            return null;
        }

        var text = lineBeforeCaret + typed;
        foreach (var pair in config.AutoClosingPairs.Where(p => p.Open.Length > 1).OrderByDescending(p => p.Open.Length))
        {
            if (pair.Open[^1] != typed || !text.EndsWith(pair.Open, StringComparison.Ordinal) || !Allowed(pair, inString, inComment))
            {
                continue;
            }

            // f" after "elif" is not an f-string: the opening must start a word.
            var start = text.Length - pair.Open.Length;
            if (start > 0 && char.IsLetterOrDigit(pair.Open[0]) && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
            {
                continue;
            }

            return pair.Close;
        }

        return null;
    }

    /// <summary>Backspace between an empty pair, (|) or "|", removes both characters.</summary>
    public static bool DeletesPair(char prev, char next, LanguageConfiguration? config = null) =>
        SinglePair(prev, config ?? LanguageConfiguration.Default) is { Close: { Length: 1 } close } && close[0] == next;

    /// <summary>
    /// Enter. The language's Enter rules come first (a " * " in JSDoc, an indent after "def f():").
    /// Otherwise the new line keeps the indentation of the current one, one level more after an
    /// opening bracket or a line matching the language's increase-indent pattern. Between a pair,
    /// {|}, the closing bracket goes to its own line:
    /// <code>
    /// {
    ///     |
    /// }
    /// </code>
    /// Spaces right after the caret are removed, so the moved text starts at the new indentation.
    /// </summary>
    /// <param name="previousLine">The line above the caret line (some Enter rules look at it).</param>
    public static EnterEdit OnEnter(string lineBeforeCaret, string lineAfterCaret, string newLine, string indentUnit,
        LanguageConfiguration? config = null, string previousLine = "")
    {
        config ??= LanguageConfiguration.Default;
        var indent = LeadingWhitespace(lineBeforeCaret);
        var removeAfter = lineAfterCaret.Length - lineAfterCaret.TrimStart(' ', '\t').Length;
        var rest = lineAfterCaret[removeAfter..];

        foreach (var rule in config.OnEnterRules)
        {
            if (!LanguageConfiguration.Matches(rule.BeforeText, lineBeforeCaret)
                || (rule.AfterText is { } after && !LanguageConfiguration.Matches(after, lineAfterCaret))
                || (rule.PreviousLineText is { } previous && !LanguageConfiguration.Matches(previous, previousLine)))
            {
                continue;
            }

            return ApplyRule(rule, indent, newLine, indentUnit, removeAfter);
        }

        var trimmedBefore = lineBeforeCaret.TrimEnd();
        foreach (var (open, close) in config.Brackets)
        {
            if (trimmedBefore.EndsWith(open, StringComparison.Ordinal))
            {
                var inner = indent + indentUnit;
                if (rest.StartsWith(close, StringComparison.Ordinal))
                {
                    return new EnterEdit(newLine + inner + newLine + indent, newLine.Length + inner.Length, removeAfter);
                }

                return new EnterEdit(newLine + inner, newLine.Length + inner.Length, removeAfter);
            }
        }

        var newIndent = config.IncreaseIndentPattern is { } increase && LanguageConfiguration.Matches(increase, lineBeforeCaret)
            ? indent + indentUnit
            : indent;
        var text = newLine + newIndent;
        return new EnterEdit(text, text.Length, removeAfter);
    }

    /// <summary>
    /// Typing a closing bracket on a line that has only whitespace so far moves the line one level
    /// left, under its opening line. Returns the new whitespace, or null to leave the line alone.
    /// </summary>
    public static string? DedentBeforeCloser(string lineBeforeCaret, string indentUnit)
    {
        if (lineBeforeCaret.Length == 0 || lineBeforeCaret.Trim().Length > 0)
        {
            return null;
        }

        return Outdent(lineBeforeCaret, indentUnit);
    }

    private static EnterEdit ApplyRule(OnEnterRule rule, string indent, string newLine, string indentUnit, int removeAfter)
    {
        // A rule that continues a comment (" * ") keeps the spaces after the caret: they align " */".
        if (rule.AppendText is { } appendText && appendText.Trim().Length > 0)
        {
            removeAfter = 0;
        }

        if (rule.RemoveText > 0)
        {
            indent = indent[..^Math.Min(rule.RemoveText, indent.Length)];
        }

        // As in VS Code: indent actions without text add one indentation step; "\t" means one step.
        var append = (rule.AppendText ?? (rule.Indent is EnterIndent.Indent or EnterIndent.IndentOutdent ? "\t" : ""))
            .Replace("\t", indentUnit, StringComparison.Ordinal);

        switch (rule.Indent)
        {
            case EnterIndent.IndentOutdent:
            {
                var inner = indent + append;
                return new EnterEdit(newLine + inner + newLine + indent, newLine.Length + inner.Length, removeAfter);
            }

            case EnterIndent.Outdent:
            {
                var text = newLine + Outdent(indent, indentUnit) + append;
                return new EnterEdit(text, text.Length, removeAfter);
            }

            default:
            {
                var text = newLine + indent + append;
                return new EnterEdit(text, text.Length, removeAfter);
            }
        }
    }

    private static string Outdent(string whitespace, string indentUnit)
    {
        if (whitespace.EndsWith(indentUnit, StringComparison.Ordinal))
        {
            return whitespace[..^indentUnit.Length];
        }

        if (whitespace.EndsWith('\t'))
        {
            return whitespace[..^1];
        }

        // Fewer spaces than one level: drop what is there.
        var spaces = whitespace.Length - whitespace.TrimEnd(' ').Length;
        return whitespace[..^Math.Min(spaces, indentUnit.Length)];
    }

    private static AutoClosingPair? SinglePair(char open, LanguageConfiguration config)
    {
        foreach (var pair in config.AutoClosingPairs)
        {
            if (pair.Open.Length == 1 && pair.Open[0] == open)
            {
                return pair;
            }
        }

        return null;
    }

    private static bool IsClosingChar(char c, LanguageConfiguration config) =>
        config.AutoClosingPairs.Any(p => p.Close.Length == 1 && p.Close[0] == c) || IsCloser(c, config);

    private static bool Allowed(AutoClosingPair pair, bool inString, bool inComment) =>
        !(pair.NotInString && inString) && !(pair.NotInComment && inComment);

    /// <summary>
    /// A pair is added only before the line end, whitespace or a character from the language's
    /// "autoCloseBefore": typing ( before "foo" gives "(foo", not "()foo".
    /// </summary>
    private static bool CanPairBefore(char next, LanguageConfiguration config) =>
        next == '\0' || char.IsWhiteSpace(next) || config.AutoCloseBefore.Contains(next);

    private static string LeadingWhitespace(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] is ' ' or '\t')
        {
            i++;
        }

        return line[..i];
    }
}
