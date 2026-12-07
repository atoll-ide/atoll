using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Atoll.Core.Editing;
using Atoll.Sdk;

namespace Atoll.Sdk.UI;

/// <summary>
/// Turns <see cref="HoverMarkdown"/> blocks into controls for hovers, parameter hints and plugins (an
/// agent's answers): paragraphs with inline styles, lists, code blocks in the editor font on a darker
/// surface, thin rules between parts. Colors are taken from the theme resources when the content is built.
/// </summary>
public static class MarkdownView
{
    public static readonly FontFamily CodeFont = new("Cascadia Code,Consolas,Courier New");

    /// <summary>Colors code with the editor's grammars and theme (set by the window); null leaves code in one color.</summary>
    public static Func<string, string?, IReadOnlyList<IReadOnlyList<CodeRun>>?>? Colorizer { get; set; }

    /// <param name="defaultLanguage">For code blocks that do not name their language: the language of the file.</param>
    /// <param name="openLink">
    /// Opens a link that is not a web address (a local file, see <see cref="HoverMarkdown.Parse"/>); web
    /// addresses go to the browser when it is null or returns false.
    /// </param>
    public static void AddBlocks(Panel target, IReadOnlyList<MarkdownBlock> blocks, StyledElement resources, string? defaultLanguage = null,
        Func<string, bool>? openLink = null)
    {
        foreach (var block in blocks)
        {
            target.Children.Add(block switch
            {
                MarkdownCode code => CodeBlock(code.Text, code.Language.Length > 0 ? code.Language : defaultLanguage, resources),
                MarkdownRule => Rule(resources),
                MarkdownParagraph paragraph => Paragraph(paragraph, resources, openLink),
                _ => new Control(),
            });
        }
    }

    public static Control CodeBlock(string text, string? language, StyledElement resources)
    {
        var block = new SelectableTextBlock
        {
            FontFamily = CodeFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        AddCode(block.Inlines ??= new InlineCollection(), text, language, null, resources);

        return new Border
        {
            Background = Brush(resources, "Ide.Surface2"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6),
            Child = block,
        };
    }

    /// <summary>
    /// Adds code as colored runs (one color when the language is unknown). The <paramref name="emphasis"/>
    /// range (the current parameter of a signature) is bold and underlined on top of its colors.
    /// </summary>
    public static void AddCode(InlineCollection inlines, string code, string? language, (int Start, int End)? emphasis,
        StyledElement resources)
    {
        var sourceLines = code.Replace("\r\n", "\n").Split('\n');
        var lines = Colorizer?.Invoke(code, language)
                    ?? sourceLines.Select(l => (IReadOnlyList<CodeRun>)new[] { new CodeRun(l, null, false, false) }).ToList();
        var lineStart = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                inlines.Add(new LineBreak());
                lineStart += (i - 1 < sourceLines.Length ? sourceLines[i - 1].Length : 0) + 1;
            }

            var position = lineStart;
            foreach (var run in lines[i])
            {
                // Split the run where the emphasis starts and ends.
                var start = position;
                var end = position + run.Text.Length;
                var cuts = new List<int> { start, end };
                if (emphasis is { } e)
                {
                    if (e.Start > start && e.Start < end) cuts.Add(e.Start);
                    if (e.End > start && e.End < end) cuts.Add(e.End);
                }

                cuts.Sort();
                for (var c = 0; c + 1 < cuts.Count; c++)
                {
                    if (cuts[c + 1] <= cuts[c])
                    {
                        continue;
                    }

                    var piece = new Run(run.Text[(cuts[c] - start)..(cuts[c + 1] - start)]);
                    if (run.Color is { } color && Color.TryParse(color, out var parsed))
                    {
                        piece.Foreground = new SolidColorBrush(parsed);
                    }

                    var emphasized = emphasis is { } em && cuts[c] >= em.Start && cuts[c + 1] <= em.End;
                    if (run.Bold || emphasized)
                    {
                        piece.FontWeight = FontWeight.Bold;
                    }

                    if (run.Italic)
                    {
                        piece.FontStyle = FontStyle.Italic;
                    }

                    if (emphasized)
                    {
                        piece.TextDecorations = TextDecorations.Underline;
                    }

                    inlines.Add(piece);
                }

                position = end;
            }
        }
    }

    public static Control Rule(StyledElement resources) =>
        new Border { Height = 1, Background = Brush(resources, "Ide.Border"), Margin = new Thickness(0, 2) };

    public static Control Paragraph(MarkdownParagraph paragraph, StyledElement resources, Func<string, bool>? openLink = null)
    {
        var text = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontWeight = paragraph.Heading ? FontWeight.SemiBold : FontWeight.Normal,
        };

        var inlines = text.Inlines ??= new InlineCollection();
        foreach (var run in paragraph.Runs)
        {
            inlines.Add(run.Link is { } url ? LinkRun(run.Text, url, resources, openLink) : StyledRun(run, resources));
        }

        if (!paragraph.Bullet && paragraph.Marker is null)
        {
            return text;
        }

        // A list item: the marker in its own column, so wrapped lines stay under the text, not under it.
        var marker = new TextBlock
        {
            Text = paragraph.Marker ?? (paragraph.Indent % 2 == 0 ? "•" : "◦"),
            Foreground = Brush(resources, "Ide.TextMuted"),
            MinWidth = paragraph.Marker is null ? 14 : 22,
        };
        var item = new DockPanel { Margin = new Thickness(4 + 16 * paragraph.Indent, 0, 0, 0) };
        DockPanel.SetDock(marker, Dock.Left);
        item.Children.Add(marker);
        item.Children.Add(text);
        return item;
    }

    /// <summary>
    /// A link: accent colored, underlined. A web address opens in the browser; anything else (a local file)
    /// goes to <paramref name="openLink"/>.
    /// </summary>
    public static Inline LinkRun(string text, string url, StyledElement resources, Func<string, bool>? openLink = null)
    {
        var label = new TextBlock
        {
            Text = text,
            Foreground = Brush(resources, "Ide.Accent"),
            TextDecorations = TextDecorations.Underline,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(label, url);
        label.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (openLink?.Invoke(url) == true)
            {
                return;
            }

            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return; // never hand a local path to the shell
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // no browser: nothing to do
            }
        };
        return new InlineUIContainer(label) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    public static Run StyledRun(MarkdownRun run, StyledElement resources)
    {
        var result = new Run(run.Text);
        if (run.Code)
        {
            result.FontFamily = CodeFont;
            result.Background = Brush(resources, "Ide.Surface2");
        }

        if (run.Bold)
        {
            result.FontWeight = FontWeight.SemiBold;
        }

        if (run.Italic)
        {
            result.FontStyle = FontStyle.Italic;
        }

        return result;
    }

    /// <summary>A theme brush, looked up from the element through its parents up to the application.</summary>
    public static IBrush? Brush(StyledElement resources, string key) =>
        resources.TryFindResource(key, out var value) && value is IBrush brush ? brush : null;
}
