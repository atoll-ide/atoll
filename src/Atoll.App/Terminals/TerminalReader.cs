using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Atoll.Core.Localization;
using XTerm;

namespace Atoll.App.Terminals;

/// <summary>
/// What a terminal printed since the last reading, as text for a screen reader. The typed command is left out
/// (the reader says the keys itself), a full-screen program (vim, less) too. Rows are counted from the start of
/// the terminal, so the place stays right when the scrollback drops old lines.
/// </summary>
public sealed class TerminalReader
{
    private const int MaxLines = 30;
    private const int MaxLength = 2000;

    private readonly Terminal _engine;
    private long _next;
    private long _typedRow = -1;
    private int _scrollback;
    private string _partial = "";

    public TerminalReader(Terminal engine) => _engine = engine;

    /// <summary>The first row of the screen.</summary>
    private long BaseRow => _engine.Buffer.TrimmedLines + _engine.Buffer.YBase;

    private long CursorRow => _engine.Buffer.TrimmedLines + _engine.Buffer.YBase + _engine.Buffer.Y;

    /// <summary>Everything up to here is not said.</summary>
    public void SkipToEnd()
    {
        _next = CursorRow;
        _partial = "";
    }

    /// <summary>The user types in the line of the cursor.</summary>
    public void Typed(ReadOnlySpan<byte> data)
    {
        // Answers of the terminal itself: the place of the cursor, what it can do, the focus.
        if (data.Length > 2 && data[0] == 0x1b && data[1] == '[' && data[^1] is (byte)'R' or (byte)'c' or (byte)'n' or (byte)'I' or (byte)'O')
        {
            return;
        }

        _typedRow = CursorRow;
        if (data.Contains((byte)'\r'))
        {
            Submitted();
        }
    }

    /// <summary>Enter: the output starts under this line.</summary>
    public void Submitted()
    {
        _typedRow = CursorRow;
        _next = CursorRow + 1;
        _partial = "";
    }

    /// <param name="quiet">Nothing was printed for a moment: the line of the cursor (a question, the next prompt) is said too.</param>
    public string Read(bool quiet)
    {
        if (_engine.IsAlternateBufferActive)
        {
            return "";
        }

        var buffer = _engine.Buffer;
        var cursor = CursorRow;
        if (buffer.YBase < _scrollback)
        {
            _next = Math.Min(_next, BaseRow); // cleared with the scrollback: the screen is new
            _partial = "";
        }
        else if (_next > cursor + 1)
        {
            _next = cursor; // the program went up to draw over its lines: what it draws is not said again
            _partial = "";
        }

        _scrollback = buffer.YBase;

        var first = Math.Max(_next, buffer.TrimmedLines);
        var lines = new List<string>();
        var text = new StringBuilder();
        for (var row = first; row < cursor; row++)
        {
            Append(text, row);
            if (row + 1 < cursor && IsWrapped(row + 1))
            {
                continue;
            }

            if (row + 1 == cursor && IsWrapped(cursor))
            {
                break; // the line goes on where the cursor is
            }

            Add(lines, text.ToString());
            text.Clear();
            _partial = "";
            _next = row + 1;
        }

        if (quiet && _next <= cursor && _typedRow != cursor)
        {
            Append(text, cursor);
            var line = text.ToString().TrimEnd();
            var said = _partial;
            if (line != said)
            {
                Add(lines, line);
                _partial = line;
            }
        }

        return Join(lines);
    }

    private void Add(List<string> lines, string line)
    {
        line = line.TrimEnd();
        if (_partial.Length > 0 && line.StartsWith(_partial, StringComparison.Ordinal))
        {
            line = line[_partial.Length..]; // its beginning was said when it was not finished
        }

        if (!string.IsNullOrWhiteSpace(line))
        {
            lines.Add(line.Trim());
        }
    }

    private static string Join(List<string> lines)
    {
        var from = lines.Count;
        var length = 0;
        while (from > 0 && lines.Count - from < MaxLines && length + lines[from - 1].Length <= MaxLength)
        {
            length += lines[--from].Length;
        }

        if (from == lines.Count && from > 0)
        {
            from--; // one very long line: its beginning
            lines[from] = lines[from][..MaxLength];
        }

        var text = string.Join("\n", lines.Skip(from));
        return from == 0 ? text : L.Plural("terminal.spoken.skipped", from, "{0} line skipped", "{0} lines skipped", from) + "\n" + text;
    }

    private bool IsWrapped(long row) => Line(row)?.IsWrapped == true;

    private void Append(StringBuilder text, long row)
    {
        if (Line(row) is { } line)
        {
            text.Append(line.TranslateToString(false, 0, line.Length));
        }
    }

    private XTerm.Buffer.BufferLine? Line(long row)
    {
        var index = row - _engine.Buffer.TrimmedLines;
        return index >= 0 && index < _engine.Buffer.Lines.Length ? _engine.Buffer.Lines[(int)index] : null;
    }
}
