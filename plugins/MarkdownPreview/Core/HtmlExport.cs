using System.Net;
using Markdig;

namespace MarkdownPreview.Core;

/// <summary>Colors of the exported page ("#RRGGBB"), taken from the IDE theme.</summary>
public sealed record ExportColors(string Background, string Text, string Muted, string Border, string Surface, string Accent);

/// <summary>
/// Markdown → a standalone HTML page in the theme's colors (same extensions as the preview). Raw HTML of the
/// file stays (people write &lt;details&gt;), but the page forbids scripts, so a &lt;script&gt; or an onerror="…"
/// in someone else's .md does nothing in the browser (docs/SECURITY.md, S7).
/// </summary>
public static class HtmlExport
{
    /// <summary>No scripts, frames, forms or plugins; the page's own styles and any images and fonts.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; img-src * data:; font-src * data:; base-uri 'none'; form-action 'none'";

    public static string Build(string markdown, string title, ExportColors c)
    {
        var body = Markdown.ToHtml(markdown, MarkdownParser.Pipeline);
        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="{{ContentSecurityPolicy}}">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>
            body { background: {{c.Background}}; color: {{c.Text}}; margin: 0; }
            main { max-width: 900px; margin: 0 auto; padding: 32px 24px 64px;
                   font: 15px/1.6 "Segoe UI", system-ui, sans-serif; }
            a { color: {{c.Accent}}; text-decoration: none; }
            a:hover { text-decoration: underline; }
            h1, h2 { border-bottom: 1px solid {{c.Border}}; padding-bottom: .3em; }
            h1, h2, h3, h4, h5, h6 { line-height: 1.25; margin: 1.4em 0 .6em; }
            h6 { color: {{c.Muted}}; }
            code, pre, kbd { font-family: "Cascadia Code", Consolas, monospace; font-size: 90%; }
            code { background: {{c.Surface}}; padding: .15em .35em; border-radius: 4px; }
            pre { background: {{c.Surface}}; padding: 12px 16px; border-radius: 8px; overflow: auto; }
            pre code { background: none; padding: 0; }
            kbd { border: 1px solid {{c.Border}}; border-bottom-width: 2px; border-radius: 4px; padding: .1em .4em; }
            blockquote { margin: 0; padding: 0 1em; color: {{c.Muted}}; border-left: 3px solid {{c.Border}}; }
            table { border-collapse: collapse; display: block; overflow: auto; }
            th, td { border: 1px solid {{c.Border}}; padding: 6px 12px; }
            th { background: {{c.Surface}}; }
            hr { border: 0; border-top: 2px solid {{c.Border}}; }
            img { max-width: 100%; }
            ul.contains-task-list { list-style: none; padding-left: 1.2em; }
            .markdown-alert { padding: .4em 1em; border-left: 3px solid {{c.Accent}}; margin: 1em 0; }
            .markdown-alert-title { font-weight: 600; }
            .markdown-alert-note { border-color: #4493f8; } .markdown-alert-tip { border-color: #3fb950; }
            .markdown-alert-important { border-color: #ab7df8; } .markdown-alert-warning { border-color: #d29922; }
            .markdown-alert-caution { border-color: #f85149; }
            </style>
            </head>
            <body>
            <main>
            {{body}}
            </main>
            </body>
            </html>
            """;
    }
}
