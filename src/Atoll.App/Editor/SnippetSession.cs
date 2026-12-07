using System;
using System.Collections.Generic;
using System.Linq;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Atoll.Core.Editing;

namespace Atoll.App.Editor;

/// <summary>
/// Tab / Shift+Tab through the placeholders of a just inserted snippet. The places are tracked with
/// anchors, so they follow the text as the user types into them. Ends at $0, on Escape, or when
/// the user goes past the last place.
/// </summary>
public sealed class SnippetSession
{
    private readonly TextArea _area;
    private readonly List<(TextAnchor Start, TextAnchor End, bool IsFinal)> _stops;
    private int _current = -1;

    public SnippetSession(TextArea area, int baseOffset, ParsedSnippet snippet)
    {
        _area = area;
        var document = area.Document;
        _stops = snippet.TabStops.Select(stop =>
        {
            var start = document.CreateAnchor(baseOffset + stop.Offset);
            start.MovementType = AnchorMovementType.BeforeInsertion;
            start.SurviveDeletion = true;
            var end = document.CreateAnchor(baseOffset + stop.Offset + stop.Length);
            end.MovementType = AnchorMovementType.AfterInsertion;
            end.SurviveDeletion = true;
            return (start, end, stop.Index == 0);
        }).ToList();
    }

    /// <summary>Selects the next place. False when there is none left: the session is over.</summary>
    public bool MoveNext()
    {
        if (_current + 1 >= _stops.Count)
        {
            return false;
        }

        _current++;
        Select(_current);
        return !_stops[_current].IsFinal; // $0 is where the caret ends up; nothing after it
    }

    public void MovePrevious()
    {
        if (_current > 0)
        {
            _current--;
            Select(_current);
        }
    }

    private void Select(int index)
    {
        var (start, end, _) = _stops[index];
        var from = Math.Min(start.Offset, end.Offset);
        var to = Math.Max(start.Offset, end.Offset);
        if (to > from)
        {
            _area.Selection = Selection.Create(_area, from, to);
        }
        else
        {
            _area.ClearSelection();
        }

        _area.Caret.Offset = to;
        _area.Caret.BringCaretToView();
    }
}
