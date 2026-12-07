using System;
using Avalonia.Controls;
using Atoll.Sdk;

namespace Atoll.App.Editor;

/// <summary>
/// A plugin's pane on a file tab (<see cref="IEditorPane"/>). The main window lays it out; this
/// class keeps the state and raises the plugin's events (a failing handler is reported, not thrown).
/// </summary>
public sealed class EditorPaneHandle : IEditorPane
{
    private readonly Func<Control> _createContent;
    private readonly Action<EditorPaneHandle> _modeSet;
    private readonly Action<EditorPaneHandle> _disposed;
    private readonly Action<EditorPaneHandle, int> _reveal;
    private readonly Action<Exception> _error;
    private Control? _content;
    private EditorPaneMode _mode;

    public EditorPaneHandle(IEditorDocument document, string title, Func<Control> createContent, EditorPaneMode mode,
        Action<EditorPaneHandle> modeSet, Action<EditorPaneHandle> disposed, Action<EditorPaneHandle, int> reveal,
        Action<Exception> error)
    {
        Document = document;
        Title = title;
        _createContent = createContent;
        _mode = mode;
        _modeSet = modeSet;
        _disposed = disposed;
        _reveal = reveal;
        _error = error;
    }

    public IEditorDocument Document { get; }

    public string Title { get; }

    public bool IsDisposed { get; private set; }

    /// <summary>The plugin's control, created on first use; null if creating it failed.</summary>
    public Control? Content
    {
        get
        {
            if (_content is null && !IsDisposed)
            {
                try
                {
                    _content = _createContent();
                }
                catch (Exception ex)
                {
                    _error(ex);
                }
            }

            return _content;
        }
    }

    public EditorPaneMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value || IsDisposed)
            {
                return;
            }

            _mode = value;
            _modeSet(this);
            RaiseChanged();
        }
    }

    public bool IsShown { get; private set; }

    public double EditorTopLine { get; private set; }

    public event Action? Changed;

    public event Action<double>? EditorScrolled;

    public void RevealInEditor(int line)
    {
        if (!IsDisposed)
        {
            _reveal(this, line);
        }
    }

    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        IsShown = false;
        _disposed(this);
    }

    public void SetShown(bool shown)
    {
        if (IsShown == shown || IsDisposed)
        {
            return;
        }

        IsShown = shown;
        RaiseChanged();
    }

    public void RaiseScrolled(double topLine)
    {
        EditorTopLine = topLine;
        if (EditorScrolled is null)
        {
            return;
        }

        try
        {
            EditorScrolled(topLine);
        }
        catch (Exception ex)
        {
            _error(ex);
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            _error(ex);
        }
    }
}
