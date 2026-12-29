using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Atoll.Core.Localization;

namespace Atoll.Sdk.UI;

/// <summary>Asks for one line of text (e.g. a new branch name). Returns null when cancelled.</summary>
public sealed class InputDialog : IdeDialog
{
    private readonly TextBox _input;

    public InputDialog(string title, string label, string initialText = "", string okText = "OK")
        : this(title, label, new TextBox { Text = initialText, Classes = { "sideInput" } }, okText)
    {
    }

    private InputDialog(string title, string label, TextBox input, string okText)
        : base(title, Body(label, input))
    {
        _input = input;
        AutomationProperties.SetName(input, label);
        AddButton(okText, primary: true, Accept);
        AddButton(L.T("dialog.cancel", "Cancel"), primary: false, Cancel);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !e.Handled)
            {
                e.Handled = true;
                Accept();
            }
        };

        Opened += (_, _) =>
        {
            _input.Focus();
            _input.SelectAll();
        };
    }

    private static Control Body(string label, TextBox input)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Message(label));
        body.Children.Add(input);
        return body;
    }

    /// <summary>An empty answer is a valid one (e.g. "empty — use the default"); still null when cancelled.</summary>
    public bool AllowEmpty { get; init; }

    protected override void Cancel() => Close(null);

    private void Accept()
    {
        var text = (_input.Text ?? "").Trim();
        if (text.Length > 0 || AllowEmpty)
        {
            Close(text);
        }
    }
}
