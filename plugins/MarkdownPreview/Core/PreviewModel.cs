using System;
using System.Collections.Generic;

namespace MarkdownPreview.Core;

// What the preview shows, without Avalonia: built from Markdig's syntax tree (and the simple HTML
// inside Markdown) on a background thread, turned into controls by Views/BlockRenderer.

[Flags]
public enum SpanStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
    Sub = 16,
    Sup = 32,
    Kbd = 64,
    Mark = 128,
}

public enum TextAlign
{
    Left,
    Center,
    Right,
}

/// <summary>A piece of a paragraph, heading or table cell.</summary>
public abstract record InlineItem;

/// <summary>Text with a style; <paramref name="Link"/> makes it a link (an address, a file or "#heading").</summary>
public sealed record TextItem(string Text, SpanStyle Style = SpanStyle.None, string? Link = null) : InlineItem;

/// <summary>An image; sizes come from the HTML width/height attributes.</summary>
public sealed record ImageItem(string Source, string Alt, double? Width = null, double? Height = null, string? Link = null) : InlineItem;

/// <summary>A hard line break.</summary>
public sealed record BreakItem : InlineItem
{
    public static readonly BreakItem Instance = new();
}

/// <summary>
/// A block of the preview. <see cref="Line"/> and <see cref="EndLine"/> are zero-based lines of the
/// Markdown source; for a top-level block <see cref="Source"/> is its text, used to keep the controls
/// of unchanged blocks while the user types.
/// </summary>
public abstract class PreviewBlock
{
    public int Line { get; set; }

    public int EndLine { get; set; }

    public string Source { get; set; } = "";

    /// <summary>
    /// How far a reused top-level block moved since it was parsed (lines inserted or removed above it).
    /// Lines of the blocks inside it move by the same amount.
    /// </summary>
    public int Shift { get; set; }

    public int CurrentLine => Line + Shift;

    public int CurrentEndLine => EndLine + Shift;
}

public sealed class ParagraphBlock : PreviewBlock
{
    public required IReadOnlyList<InlineItem> Inlines { get; init; }

    public TextAlign Align { get; init; }
}

public sealed class HeadingBlock : PreviewBlock
{
    public required int Level { get; init; }

    public required IReadOnlyList<InlineItem> Inlines { get; init; }

    /// <summary>The anchor of "#..." links (GitHub style), or null.</summary>
    public string? Id { get; init; }

    public TextAlign Align { get; init; }
}

public sealed class CodeBlockItem : PreviewBlock
{
    /// <summary>The fence's language ("ts", "python"), or empty.</summary>
    public required string Language { get; init; }

    public required string Text { get; init; }
}

public sealed class QuoteBlockItem : PreviewBlock
{
    public required IReadOnlyList<PreviewBlock> Children { get; init; }

    /// <summary>GitHub alert ("NOTE", "TIP", "IMPORTANT", "WARNING", "CAUTION"), or null for a plain quote.</summary>
    public string? Alert { get; init; }
}

public sealed class ListEntry
{
    public required IReadOnlyList<PreviewBlock> Children { get; init; }

    /// <summary>A task list item: checked or not; null for an ordinary item.</summary>
    public bool? Task { get; init; }

    public int Line { get; init; }
}

public sealed class ListBlockItem : PreviewBlock
{
    public required bool Ordered { get; init; }

    public int Start { get; init; } = 1;

    /// <summary>Items are separated by blank lines (more space between them).</summary>
    public bool Loose { get; init; }

    public required IReadOnlyList<ListEntry> Items { get; init; }
}

public sealed class TableRowItem
{
    public required bool IsHeader { get; init; }

    public required IReadOnlyList<IReadOnlyList<InlineItem>> Cells { get; init; }
}

public sealed class TableBlockItem : PreviewBlock
{
    public required IReadOnlyList<TextAlign> Columns { get; init; }

    public required IReadOnlyList<TableRowItem> Rows { get; init; }
}

public sealed class RuleBlock : PreviewBlock;

/// <summary>An HTML &lt;details&gt; with its &lt;summary&gt;: a section that opens on click.</summary>
public sealed class DetailsBlock : PreviewBlock
{
    public List<InlineItem> Summary { get; } = new();

    public List<PreviewBlock> Children { get; } = new();

    /// <summary>Open or closed; kept while the block is reused.</summary>
    public bool IsOpen { get; set; }
}
