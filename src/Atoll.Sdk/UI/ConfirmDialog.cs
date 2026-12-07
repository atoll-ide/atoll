using Avalonia.Input;
using Atoll.Core.Localization;

namespace Atoll.Sdk.UI;

/// <summary>Cancel is the default value, so closing the dialog any other way means "cancel".</summary>
public enum ConfirmResult
{
    Cancel = 0,
    Save,
    Discard
}

/// <summary>"Save changes?" dialog in the IDE style: Save / Don't save / Cancel.</summary>
public sealed class ConfirmDialog : IdeDialog
{
    /// <summary>The default of <c>discardText</c>: "Don't Save" in the UI language (null already means "no such button").</summary>
    public const string DefaultDiscard = "\0default";

    /// <param name="saveText">Text of the main button; null — "Save".</param>
    /// <param name="discardText">Text of the middle button; null hides it (plain "OK / Cancel" dialog).</param>
    public ConfirmDialog(string title, string message, string? saveText = null, string? discardText = DefaultDiscard)
        : base(title, Message(message))
    {
        saveText ??= L.T("dialog.save", "Save");
        if (discardText == DefaultDiscard)
        {
            discardText = L.T("dialog.dontSave", "Don't Save");
        }

        // Least destructive first from the right: Cancel, then Don't save, then the main action.
        var save = AddButton(saveText, primary: true, () => Close(ConfirmResult.Save));
        if (discardText is not null)
        {
            AddButton(discardText, primary: false, () => Close(ConfirmResult.Discard));
        }
        AddButton(L.T("dialog.cancel", "Cancel"), primary: false, Cancel);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !e.Handled)
            {
                e.Handled = true;
                Close(ConfirmResult.Save);
            }
        };

        Opened += (_, _) => save.Focus();
    }

    protected override void Cancel() => Close(ConfirmResult.Cancel);
}
