using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Atoll.Sdk;
using MarkdownPreview.Core;
using MarkdownPreview.Views;
using Atoll.Core.Localization;

namespace MarkdownPreview;

/// <summary>
/// Markdown preview as a plugin: every open Markdown file gets "Код / Рядом / Просмотр" on its tab,
/// Ctrl+Shift+V shows the preview next to the code, and the file can be exported to HTML.
/// </summary>
public sealed class MarkdownPreviewEntry : IIdePlugin
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".mdown", ".mkd", ".mkdn",
    };

    private readonly Dictionary<IEditorDocument, PreviewController> _previews = new(ReferenceEqualityComparer.Instance);
    private readonly List<IDisposable> _registrations = new();
    private IIdeHost? _host;

    public void Activate(IIdeHost host)
    {
        _host = host;
        host.Editor.DocumentOpened += OnOpened;
        host.Editor.DocumentClosed += OnClosed;
        host.ThemeChanged += OnThemeChanged;
        foreach (var document in host.Editor.OpenDocuments)
        {
            OnOpened(document);
        }

        _registrations.Add(host.AddCommand("markdown.side", L.T("markdown.command.side", "Markdown: Preview Side by Side"),
            new KeyGesture(Key.V, KeyModifiers.Control | KeyModifiers.Shift), () => Toggle(EditorPaneMode.Split)));
        _registrations.Add(host.AddCommand("markdown.only", L.T("markdown.command.only", "Markdown: Preview Instead of Code"), null, () => Toggle(EditorPaneMode.Pane)));
        _registrations.Add(host.AddCommand("markdown.export", L.T("markdown.command.export", "Markdown: Export to HTML…"), null, () => _ = ExportAsync()));
    }

    public void Deactivate()
    {
        if (_host is { } host)
        {
            host.Editor.DocumentOpened -= OnOpened;
            host.Editor.DocumentClosed -= OnClosed;
            host.ThemeChanged -= OnThemeChanged;
        }

        foreach (var preview in _previews.Values)
        {
            preview.Dispose();
        }

        _previews.Clear();
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _host = null;
    }

    public static bool IsMarkdown(IEditorDocument document) =>
        document.LanguageId == "markdown" || Extensions.Contains(Path.GetExtension(document.FilePath));

    private void OnOpened(IEditorDocument document)
    {
        if (_host is { } host && IsMarkdown(document) && !_previews.ContainsKey(document))
        {
            _previews[document] = new PreviewController(host, document);
        }
    }

    private void OnClosed(IEditorDocument document)
    {
        if (_previews.Remove(document, out var preview))
        {
            preview.Dispose();
        }
    }

    private void OnThemeChanged()
    {
        foreach (var preview in _previews.Values)
        {
            preview.OnThemeChanged();
        }
    }

    private PreviewController? ActivePreview()
    {
        if (_host?.Editor.Active is { } document && _previews.TryGetValue(document, out var preview))
        {
            return preview;
        }

        _host?.SetStatus(L.T("markdown.onlyMarkdown", "Preview is available for Markdown files (.md): open such a file"));
        return null;
    }

    /// <summary>Shows the preview in this mode, or the code again when it is already shown so.</summary>
    private void Toggle(EditorPaneMode mode)
    {
        if (ActivePreview() is { } preview)
        {
            preview.Pane.Mode = preview.Pane.Mode == mode ? EditorPaneMode.Code : mode;
        }
    }

    private async Task ExportAsync()
    {
        if (_host is not { } host || ActivePreview() is not { } preview)
        {
            return;
        }

        var document = preview.Pane.Document;
        var folder = Path.GetDirectoryName(document.FilePath);
        var name = Path.GetFileNameWithoutExtension(document.FilePath);
        var storage = host.Window.StorageProvider;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("markdown.export.title", "Export to HTML"),
            SuggestedFileName = name + ".html",
            DefaultExtension = "html",
            FileTypeChoices = new[] { new FilePickerFileType("HTML") { Patterns = new[] { "*.html", "*.htm" } } },
            SuggestedStartLocation = folder is null ? null : await storage.TryGetFolderFromPathAsync(folder),
        });

        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            var html = HtmlExport.Build(document.GetText(), name, ThemeColors());
            await File.WriteAllTextAsync(path, html, new UTF8Encoding(false));
            host.SetStatus(L.T("markdown.export.saved", "Saved: {0}", path));
        }
        catch (Exception ex)
        {
            host.SetStatus(L.T("markdown.export.failed", "Could not save the HTML: {0}", ex.Message));
        }
    }

    private static ExportColors ThemeColors()
    {
        static string Hex(string key, string fallback) =>
            BlockRenderer.Theme(key, Brushes.Transparent) is ISolidColorBrush { Color: var c } && c.A > 0
                ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
                : fallback;

        return new ExportColors(
            Hex("Ide.IslandBg", "#1E1F22"), Hex("Ide.Text", "#DFE1E5"), Hex("Ide.TextMuted", "#8C8F94"),
            Hex("Ide.Border", "#393B40"), Hex("Ide.Surface2", "#2B2D30"), Hex("Ide.Accent", "#3574F0"));
    }
}
