using Avalonia.Input;

namespace Atoll.Sdk.UI;

/// <summary>A message with a single OK button (an error or a notice: there is nothing to cancel).</summary>
public sealed class MessageDialog : IdeDialog
{
    public MessageDialog(string title, string message)
        : base(title, Message(message))
    {
        var ok = AddButton("OK", primary: true, Cancel);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !e.Handled)
            {
                e.Handled = true;
                Cancel();
            }
        };

        Opened += (_, _) => ok.Focus();
    }

    protected override void Cancel() => Close();
}
