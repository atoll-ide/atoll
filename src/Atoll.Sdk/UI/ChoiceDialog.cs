using System.Collections.Generic;
using System.Linq;

namespace Atoll.Sdk.UI;

/// <summary>
/// A message with buttons of the caller's choice (a language server's question, for example).
/// Returns the text of the pressed button, or null when the dialog is closed (Esc, ×).
/// </summary>
public sealed class ChoiceDialog : IdeDialog
{
    public ChoiceDialog(string title, string message, IReadOnlyList<string> choices)
        : base(title, Message(message))
    {
        // The first choice is the main one; buttons go from the right in the order given.
        foreach (var (choice, index) in choices.Select((c, i) => (c, i)))
        {
            var text = choice;
            AddButton(text, primary: index == 0, () => Close(text));
        }

        if (choices.Count == 0)
        {
            AddButton("OK", primary: true, Cancel);
        }
    }

    protected override void Cancel() => Close(null);
}
