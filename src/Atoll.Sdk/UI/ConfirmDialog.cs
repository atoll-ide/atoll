using Avalonia.Input;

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
    /// <param name="discardText">Text of the middle button; null hides it (plain "OK / Cancel" dialog).</param>
    public ConfirmDialog(string title, string message, string saveText = "Сохранить", string? discardText = "Не сохранять")
        : base(title, Message(message))
    {
        // Least destructive first from the right: Cancel, then Don't save, then the main action.
        var save = AddButton(saveText, primary: true, () => Close(ConfirmResult.Save));
        if (discardText is not null)
        {
            AddButton(discardText, primary: false, () => Close(ConfirmResult.Discard));
        }
        AddButton("Отмена", primary: false, Cancel);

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
