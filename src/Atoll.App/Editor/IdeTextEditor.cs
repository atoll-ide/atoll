using System;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Atoll.Core.Localization;

namespace Atoll.App.Editor;

/// <summary>AvaloniaEdit's editor that a screen reader can read (AvaloniaEdit itself says nothing to it).</summary>
public sealed class IdeTextEditor : TextEditor
{
    public IdeTextEditor() : base(new IdeTextArea())
    {
        Focusable = true; // TextEditor's own default does not reach a derived class, and Focus() did nothing
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw); // only the text area in it has something to say
    }

    /// <summary>The name of the file, said before the line: another tab brings another file into the same editor.</summary>
    public string? FileTitle
    {
        get => ((IdeTextArea)TextArea).FileTitle;
        set => ((IdeTextArea)TextArea).FileTitle = value;
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);
}

/// <summary>The part of the editor that has the focus.</summary>
internal sealed class IdeTextArea : TextArea
{
    private string? _fileTitle;

    public string? FileTitle
    {
        get => _fileTitle;
        set
        {
            if (_fileTitle != value)
            {
                _fileTitle = value;
                FileTitleChanged?.Invoke();
            }
        }
    }

    public event Action? FileTitleChanged;

    protected override Type StyleKeyOverride => typeof(TextArea);

    protected override AutomationPeer OnCreateAutomationPeer() => new IdeTextAreaPeer(this);
}

/// <summary>
/// Avalonia has no text pattern of UI Automation, so the code is a text field whose value is the line of the
/// caret, or the selection: a screen reader reads it when the caret moves to another line, the selection
/// changes or the line is edited. Created only when something asks for it, so without a reader it costs nothing.
/// </summary>
internal sealed class IdeTextAreaPeer : ControlAutomationPeer, IValueProvider
{
    private const int MaxLength = 1000; // a minified file is one line of megabytes

    private readonly IdeTextArea _area;
    private string _last = "";

    public IdeTextAreaPeer(IdeTextArea area) : base(area)
    {
        _area = area;
        _last = Read();
        area.Caret.PositionChanged += (_, _) => Update();
        area.SelectionChanged += (_, _) => Update();
        area.FileTitleChanged += () => RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, null, GetName());
    }

    public bool IsReadOnly => true; // typing goes through the keyboard; replacing a line from outside would skip the editor's rules

    public string? Value => Read();

    public void SetValue(string? value) => throw new InvalidOperationException("The code is changed with the keyboard.");

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;

    protected override string? GetNameCore() => _area.FileTitle is { } file
        ? L.T("editor.fileName", "{0}, line {1}", file, _area.Caret.Line)
        : L.T("editor.name", "Code, line {0}", _area.Caret.Line);

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    private void Update()
    {
        var now = Read();
        if (now == _last)
        {
            return;
        }

        var old = _last;
        _last = now;
        RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, old, now);
    }

    private string Read()
    {
        if (_area.Document is not { } document)
        {
            return "";
        }

        if (!_area.Selection.IsEmpty)
        {
            var segment = _area.Selection.SurroundingSegment;
            return document.GetText(segment.Offset, Math.Min(segment.Length, MaxLength));
        }

        var line = document.GetLineByNumber(Math.Clamp(_area.Caret.Line, 1, document.LineCount));
        return document.GetText(line.Offset, Math.Min(line.Length, MaxLength));
    }
}
