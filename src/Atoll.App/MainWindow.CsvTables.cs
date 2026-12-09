using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using Atoll.App.UI;
using Atoll.Core.Files;
using Atoll.Core.Localization;
using Atoll.Sdk;

namespace Atoll.App;

/// <summary>
/// CSV and TSV files get "Code / Side by Side / Table" (the editor pane of IIdeHost, as the Markdown preview): the
/// table is built when first shown, parsed in the background, and refreshed half a second after the last edit.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<IEditorDocument, CsvTable> _csvTables = new();

    private void InitCsvTables()
    {
        _editorService.DocumentOpened += document =>
        {
            if (DelimitedText.IsDelimited(document.FilePath) && !_csvTables.ContainsKey(document))
            {
                _csvTables[document] = new CsvTable(this, document);
            }
        };
        _editorService.DocumentClosed += document =>
        {
            if (_csvTables.Remove(document, out var table))
            {
                table.Dispose();
            }
        };
    }

    private sealed class CsvTable : IDisposable
    {
        private readonly IEditorDocument _document;
        private readonly IEditorPane _pane;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private CsvTableView? _view;
        private bool _dirty = true;
        private bool _busy;

        public CsvTable(MainWindow window, IEditorDocument document)
        {
            _document = document;
            _pane = ((IIdeHost)window).AttachEditorPane(document, L.T("csv.table", "Table"), () =>
            {
                _view = new CsvTableView(line => _pane!.RevealInEditor(line));
                Dispatcher.UIThread.Post(() => _ = RefreshAsync());
                return _view;
            });
            _pane.Changed += () =>
            {
                if (_pane.IsShown && _dirty)
                {
                    _ = RefreshAsync();
                }
            };
            document.Changed += OnChanged;
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                _ = RefreshAsync();
            };
        }

        private void OnChanged(IEditorDocument document, DocumentChange change)
        {
            _dirty = true;
            if (_pane.IsShown)
            {
                _timer.Stop();
                _timer.Start();
            }
        }

        private async Task RefreshAsync()
        {
            if (_view is null || !_pane.IsShown || _busy)
            {
                return;
            }

            _busy = true;
            _dirty = false;
            try
            {
                var text = _document.GetText();
                var path = _document.FilePath;
                var table = await Task.Run(() => DelimitedText.Parse(text, DelimitedText.DelimiterFor(path, text)));
                _view.Show(table);
            }
            finally
            {
                _busy = false;
            }

            if (_dirty)
            {
                _timer.Start(); // edited while parsing
            }
        }

        public void Dispose()
        {
            _timer.Stop();
            _document.Changed -= OnChanged;
            _pane.Dispose();
        }
    }
}
