using System;
using System.Collections.Generic;
using System.Reflection;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Rendering;
using Atoll.Core.Localization;

namespace Atoll.App.Editor;

/// <summary>
/// Stops drawing a line after <see cref="MaxShown"/> characters and shows "⋯ N more characters" instead of the
/// rest. AvaloniaEdit lays out a whole line at once: a minified 20 MB JSON in one line took 4.6 GB of memory and
/// still drew nothing. The hidden part stays in the document — it is saved, copied and searched as usual.
/// VS Code does the same (editor.stopRenderingLineAfter, 10 000).
/// </summary>
/// <remarks>
/// Not an element generator: AvaloniaEdit does not ask generators about lines longer than 3000 characters and
/// puts such a line into one text element. This transformer runs first, splits that element after
/// <see cref="MaxShown"/> characters and puts a mark in place of the second part. A new element's position in the
/// line is set by AvaloniaEdit only (internal setters) — taken here by reflection; if that ever fails, lines are
/// drawn whole as before.
/// </remarks>
public sealed class LongLineTransformer : IVisualLineTransformer
{
    /// <summary>Characters of a line that are drawn.</summary>
    public const int MaxShown = 10_000;

    private static readonly Action<VisualLineElement, int>? SetVisualColumn = Setter("VisualColumn");
    private static readonly Action<VisualLineElement, int>? SetRelativeTextOffset = Setter("RelativeTextOffset");
    private static readonly MethodInfo? SetTextRunProperties =
        typeof(VisualLineElement).GetMethod("SetTextRunProperties", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Color of the "⋯ N more" mark (the theme's muted text).</summary>
    public IBrush? Foreground { get; set; }

    public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
    {
        var line = context.VisualLine.FirstDocumentLine;
        if (line.Length <= MaxShown || elements.Count != 1 || elements[0] is not VisualLineText text
            || text.DocumentLength != line.Length || SetVisualColumn is null || SetRelativeTextOffset is null
            || SetTextRunProperties is null)
        {
            return;
        }

        text.Split(MaxShown, elements, 0);
        var tail = elements[1];
        var mark = new HiddenTail(tail.VisualLength, Foreground);
        SetVisualColumn(mark, tail.VisualColumn);
        SetRelativeTextOffset(mark, tail.RelativeTextOffset);
        SetTextRunProperties.Invoke(mark, new object[] { tail.TextRunProperties.Clone() });
        elements[1] = mark;
    }

    private static Action<VisualLineElement, int>? Setter(string property)
    {
        var setter = typeof(VisualLineElement).GetProperty(property)?.GetSetMethod(nonPublic: true);
        return setter is null ? null : setter.CreateDelegate<Action<VisualLineElement, int>>();
    }

    /// <summary>The hidden rest of a line: drawn as one mark, the caret stops only at its edges.</summary>
    private sealed class HiddenTail(int length, IBrush? foreground) : VisualLineElement(length, length)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            if (startVisualColumn != VisualColumn)
            {
                // The rest of the line, and its end, in one go: one text line, not one per hidden character.
                return new TextEndOfParagraph(VisualColumn + VisualLength - startVisualColumn);
            }

            var properties = TextRunProperties.Clone();
            if (foreground is not null)
            {
                properties.SetForegroundBrush(foreground);
            }

            var label = L.T("editor.longLine", "  ⋯ {0:N0} more characters are not shown: the line is too long", VisualLength);
            var prepared = FormattedTextElement.PrepareText(TextFormatter.Current, label, properties);
            return new FormattedTextRun(new FormattedTextElement(prepared, 1), properties);
        }
    }
}
