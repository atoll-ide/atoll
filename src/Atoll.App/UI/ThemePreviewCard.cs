using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Linq;
using Atoll.App.Theme;
using Atoll.Core.Settings;

namespace Atoll.App.UI;

/// <summary>
/// A miniature of our IDE drawn with a theme's real colors: window background, top bar with tabs,
/// file tree island and an editor island with a real little component (TypeScript + JSX) whose every
/// word is a bar of its length in its group's color — all eleven groups appear. Click selects the theme.
/// </summary>
public sealed class ThemePreviewCard : Control
{
    // Null group: operators and punctuation (the theme's own color for them, else text).
    // Short lines, many of them: the code runs down the whole miniature like a real file.
    private static readonly (SyntaxGroup? Group, string Text)[][] Code =
    [
        [(SyntaxGroup.Comment, "// Badge for frequent users")],
        [(SyntaxGroup.Keyword, "import"), (null, "{"), (SyntaxGroup.Function, "use"), (null, "}"), (SyntaxGroup.Keyword, "from"), (SyntaxGroup.String, "\"react\""), (null, ";")],
        [],
        [(SyntaxGroup.Keyword, "type"), (SyntaxGroup.Type, "Props"), (null, "= {")],
        [(SyntaxGroup.Property, "  user"), (null, ":"), (SyntaxGroup.Type, "User"), (null, ";")],
        [(SyntaxGroup.Property, "  limit"), (null, ":"), (SyntaxGroup.Type, "number"), (null, ";")],
        [(null, "};")],
        [],
        [(SyntaxGroup.Keyword, "export"), (SyntaxGroup.Keyword, "function"), (SyntaxGroup.Function, "Badge"), (null, "(")],
        [(null, "  {"), (SyntaxGroup.Parameter, "user"), (null, ","), (SyntaxGroup.Parameter, "limit"), (null, "="), (SyntaxGroup.Number, "3"), (null, "}:"), (SyntaxGroup.Type, "Props")],
        [(null, ") {")],
        [(SyntaxGroup.Keyword, "  const"), (SyntaxGroup.Variable, "seen"), (null, "="), (SyntaxGroup.Function, "use"), (null, "("), (SyntaxGroup.Variable, "user"), (null, ");")],
        [(SyntaxGroup.Keyword, "  if"), (null, "("), (SyntaxGroup.Variable, "seen"), (null, "."), (SyntaxGroup.Property, "count"), (null, ">"), (SyntaxGroup.Variable, "limit"), (null, ")")],
        [(SyntaxGroup.Keyword, "    return"), (SyntaxGroup.Number, "null"), (null, ";")],
        [(SyntaxGroup.Keyword, "  return"), (null, "(")],
        [(null, "    <"), (SyntaxGroup.Tag, "span"), (SyntaxGroup.Attribute, "className"), (null, "="), (SyntaxGroup.String, "\"hot\""), (null, ">")],
        [(null, "      {"), (SyntaxGroup.Variable, "user"), (null, "."), (SyntaxGroup.Property, "name"), (null, "}")],
        [(null, "    </"), (SyntaxGroup.Tag, "span"), (null, ">")],
        [(null, "  );")],
        [(null, "}")],
    ];

    /// <summary>Width of the longest line in characters (leading spaces and gaps between words included).</summary>
    private static readonly int LongestLine = Code.Max(line =>
        line.Sum(t => t.Text.Length) + Math.Max(0, line.Length - 1));

    private bool _isSelected;
    private bool _isHovered;

    public ThemeColors Preset { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            InvalidateVisual();
        }
    }

    private bool _hideCheck;

    /// <summary>The corner is taken by the delete button for a while: do not draw the check mark there.</summary>
    public bool HideCheck
    {
        get => _hideCheck;
        set
        {
            if (_hideCheck == value) return;
            _hideCheck = value;
            InvalidateVisual();
        }
    }

    public event Action<ThemeColors>? Selected;

    public ThemePreviewCard(ThemeColors theme)
    {
        Preset = theme;
        MinHeight = 120;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, theme.Name);
    }

    public override void Render(DrawingContext context)
    {
        var p = ThemeEngine.Derive(Preset);
        var card = new Rect(Bounds.Size).Deflate(1.5);
        if (card.Width <= 20 || card.Height <= 20)
        {
            return;
        }

        var borderBrush = new SolidColorBrush(_isSelected ? p.Accent : _isHovered ? p.TextMuted : p.Border);
        var borderPen = new Pen(borderBrush, _isSelected ? 2 : 1);
        context.DrawRectangle(new SolidColorBrush(p.WindowBg), borderPen, card, 10, 10);

        var island = new SolidColorBrush(p.IslandBg);
        var islandPen = new Pen(new SolidColorBrush(p.Border), 0.75);
        const double gap = 4;
        var inner = card.Deflate(6);

        // Top bar with tabs
        var top = new Rect(inner.X, inner.Y, inner.Width, 14);
        context.DrawRectangle(island, islandPen, top, 3, 3);
        DrawBar(context, p.Accent, top.X + 6, top.Center.Y, 16);
        DrawBar(context, p.TextMuted, top.X + 26, top.Center.Y, 12);
        DrawBar(context, p.TextMuted, top.X + 42, top.Center.Y, 12);

        // Body: file tree island and editor island
        var bodyY = top.Bottom + gap;
        var bodyHeight = inner.Bottom - bodyY;
        var sideWidth = Math.Round(inner.Width * 0.24);
        var side = new Rect(inner.X, bodyY, sideWidth, bodyHeight);
        var editor = new Rect(side.Right + gap, bodyY, inner.Right - side.Right - gap, bodyHeight);

        context.DrawRectangle(island, islandPen, side, 3, 3);
        context.DrawRectangle(island, islandPen, editor, 3, 3);

        // File tree rows, the third one highlighted as selected
        for (var i = 0; i < 12; i++)
        {
            var y = side.Y + 9 + i * 11;
            if (y > side.Bottom - 6) break;

            var selected = i == 2;
            if (selected)
            {
                var row = new Rect(side.X + 3, y - 4.5, side.Width - 6, 9);
                context.DrawRectangle(new SolidColorBrush(p.Surface2), null, row, 2, 2);
            }

            context.DrawEllipse(new SolidColorBrush(selected ? p.Accent : p.TextMuted), null,
                new Point(side.X + 8, y), 1.8, 1.8);
            DrawBar(context, selected ? p.Text : p.TextMuted, side.X + 13, y, Math.Min(side.Width - 18, 12 + (i % 3) * 4), 2.5);
        }

        DrawCode(context, editor.Deflate(new Thickness(7, 7, 6, 5)), p);

        if (_isSelected && !_hideCheck)
        {
            DrawCheck(context, new Point(card.Right - 11, card.Y + 11), p.Accent);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Selected?.Invoke(Preset);
        e.Handled = true;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _isHovered = true;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _isHovered = false;
        InvalidateVisual();
    }

    /// <summary>The code, word by word: a bar as long as the word, a gap where the space is.</summary>
    private void DrawCode(DrawingContext context, Rect area, DerivedPalette p)
    {
        // The code fills the editor island: as wide as the longest line, as tall as all the lines.
        // Lines fill the height; a character is as wide as in a monospace font of that line height.
        var lineHeight = Math.Min(12, area.Height / Code.Length);
        var charWidth = Math.Min(lineHeight * 0.48, area.Width / LongestLine);
        var barHeight = Math.Clamp(lineHeight * 0.45, 2, 4.5);
        var punctuation = new SolidColorBrush(PunctuationColor(p));
        for (var i = 0; i < Code.Length; i++)
        {
            var y = area.Y + lineHeight * (i + 0.5);
            if (y > area.Bottom) break;

            var x = area.X;
            foreach (var (group, text) in Code[i])
            {
                var word = text.TrimStart();
                x += (text.Length - word.Length) * charWidth; // indentation
                var width = word.Length * charWidth;
                if (x + width > area.Right) break;

                var brush = group is { } g ? new SolidColorBrush(Preset.Syntax(g)) : punctuation;
                context.DrawRectangle(brush, null, new Rect(x, y - barHeight / 2, width, barHeight), barHeight / 2, barHeight / 2);
                x += width + charWidth; // the space after the word
            }
        }
    }

    /// <summary>Operators and brackets: as the imported theme colors them, otherwise like text.</summary>
    private Color PunctuationColor(DerivedPalette p) =>
        Preset.TokenColors is { } rules && TokenRules.ColorOf(rules, "keyword.operator") is { } hex && Color.TryParse(hex, out var c)
            ? c
            : p.Text;

    protected override Size MeasureOverride(Size availableSize)
    {
        // About 4:3: the code runs down the whole card.
        var width = double.IsInfinity(availableSize.Width) ? 240 : availableSize.Width;
        return new Size(width, Math.Clamp(width * 0.75, MinHeight, 240));
    }

    private static void DrawBar(DrawingContext context, Color color, double x, double centerY, double width, double height = 3)
    {
        context.DrawRectangle(new SolidColorBrush(color), null, new Rect(x, centerY - height / 2, width, height), height / 2, height / 2);
    }

    private static void DrawCheck(DrawingContext context, Point center, Color accent)
    {
        context.DrawEllipse(new SolidColorBrush(accent), new Pen(Brushes.White, 1.2), center, 7, 7);

        var check = new StreamGeometry();
        using (var g = check.Open())
        {
            g.BeginFigure(new Point(center.X - 3.2, center.Y + 0.2), false);
            g.LineTo(new Point(center.X - 0.8, center.Y + 2.5));
            g.LineTo(new Point(center.X + 3.4, center.Y - 2.4));
            g.EndFigure(false);
        }

        var pen = new Pen(Brushes.White, 1.6) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        context.DrawGeometry(null, pen, check);
    }
}
