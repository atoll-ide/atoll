using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Atoll.Sdk;
using MarkdownPreview.Core;
using MarkdownPreview.Views;
using Atoll.Core.Localization;

namespace MarkdownPreview;

/// <summary>
/// The preview of one open Markdown file: its pane on the file's tab, parsing in the background
/// after a short pause in typing, scrolling along with the editor, links and double clicks.
/// Costs nothing until the preview is shown for the first time.
/// </summary>
internal sealed class PreviewController : IDisposable
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(150);

    private readonly IIdeHost _host;
    private readonly IEditorDocument _document;
    private readonly IEditorPane _pane;
    private readonly ImageCache _images = new();
    private readonly DispatcherTimer _timer;
    private PreviewView? _view;
    private bool _dirty = true;
    private bool _busy;
    private bool _disposed;

    public PreviewController(IIdeHost host, IEditorDocument document)
    {
        _host = host;
        _document = document;
        _timer = new DispatcherTimer { Interval = TypingPause };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _ = RefreshAsync();
        };

        _pane = host.AttachEditorPane(document, L.T("markdown.preview", "Preview"), CreateView);
        _pane.Changed += OnPaneChanged;
        _pane.EditorScrolled += OnEditorScrolled;
        document.Changed += OnDocumentChanged;
    }

    public IEditorPane Pane => _pane;

    /// <summary>Last update: parsing and showing, in milliseconds (for the status bar and measurements).</summary>
    public (long ParseMs, long ShowMs, int Blocks) LastTiming { get; private set; }

    private Control CreateView()
    {
        _view = new PreviewView(NewRenderer());
        _dirty = true;
        Dispatcher.UIThread.Post(() => _ = RefreshAsync());
        return _view;
    }

    private BlockRenderer NewRenderer() => new(new RenderContext
    {
        Colorize = _host.Editor.Colorize,
        OpenLink = OpenLink,
        Reveal = line => _pane.RevealInEditor(line),
        Images = _images,
        BaseFolder = Path.GetDirectoryName(_document.FilePath),
    });

    public void OnThemeChanged()
    {
        _view?.SetRenderer(NewRenderer());
    }

    private void OnPaneChanged()
    {
        if (_pane.IsShown && _dirty)
        {
            _ = RefreshAsync();
        }
    }

    private void OnDocumentChanged(IEditorDocument document, DocumentChange change)
    {
        _dirty = true;
        if (_pane.IsShown)
        {
            _timer.Stop();
            _timer.Start();
        }
    }

    private void OnEditorScrolled(double line)
    {
        if (_pane.IsShown && !_busy)
        {
            _view?.ScrollToLine(line);
        }
    }

    private async Task RefreshAsync()
    {
        if (_disposed || _view is null || !_pane.IsShown || _busy)
        {
            return;
        }

        _busy = true;
        _dirty = false;
        var text = _document.GetText();
        var clock = Stopwatch.StartNew();
        try
        {
            var blocks = await Task.Run(() => MarkdownParser.Parse(text));
            var parseMs = clock.ElapsedMilliseconds;
            if (_disposed)
            {
                return;
            }

            _view.SetBlocks(blocks);
            LastTiming = (parseMs, clock.ElapsedMilliseconds - parseMs, blocks.Count);
            if (_pane.Mode == EditorPaneMode.Split)
            {
                _view.ScrollToLine(_pane.EditorTopLine);
            }
        }
        catch (Exception ex)
        {
            _host.SetStatus(L.T("markdown.error", "Markdown preview: {0}", ex.Message));
        }
        finally
        {
            _busy = false;
        }

        if (_dirty && _pane.IsShown)
        {
            _timer.Stop();
            _timer.Start(); // typed while parsing
        }
    }

    // ---------- Links ----------

    private void OpenLink(string link)
    {
        if (link.Length == 0)
        {
            return;
        }

        if (link.StartsWith('#'))
        {
            if (_view?.ScrollToHeading(Uri.UnescapeDataString(link[1..])) != true)
            {
                _host.SetStatus(L.T("markdown.noHeading", "The file has no heading {0}", link));
            }

            return;
        }

        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
        {
            // Only web and mail addresses go to the system: other schemes could start programs.
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _host.SetStatus(L.T("markdown.linkFailed", "Could not open the link: {0}", ex.Message));
            }

            return;
        }

        if (LinkTarget.LocalFile(link, Path.GetDirectoryName(_document.FilePath)) is { } path)
        {
            if (File.Exists(path))
            {
                _ = _host.OpenFileAsync(path);
            }
            else
            {
                _host.SetStatus(L.T("markdown.fileNotFound", "File not found: {0}", path));
            }

            return;
        }

        _host.SetStatus(L.T("markdown.linkNotAllowed", "The link cannot be opened from the preview: {0}", link));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _document.Changed -= OnDocumentChanged;
        _pane.Changed -= OnPaneChanged;
        _pane.EditorScrolled -= OnEditorScrolled;
        _pane.Dispose();
    }
}
