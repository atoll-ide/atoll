using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace SftpPlugin.Views;

/// <summary>Asks for the password when none is stored or the server refused it. Null when cancelled.</summary>
public sealed class PasswordDialog : IdeDialog
{
    private readonly TextBox _password;
    private readonly CheckBox _remember;

    public PasswordDialog(string title, string message, bool remember)
        : this(title, message,
            new TextBox { Classes = { "sideInput" }, PasswordChar = '•' },
            RememberBox(remember))
    {
    }

    private PasswordDialog(string title, string message, TextBox password, CheckBox remember)
        : base(title, Body(message, password, remember))
    {
        _password = password;
        _remember = remember;
        AddButton(L.T("sftp.password.connect", "Connect"), primary: true, Accept);
        AddButton(L.T("sftp.login.cancel", "Cancel"), primary: false, Cancel);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !e.Handled)
            {
                e.Handled = true;
                Accept();
            }
        };
        Opened += (_, _) => _password.Focus();
    }

    public sealed record Answer(string Password, bool Remember);

    /// <summary>
    /// "Remember" keeps the password in Windows' credential store: encrypted for this user, but any program
    /// running as this user can read it (docs/SECURITY.md, S13) — said in the tooltip, the choice stays.
    /// </summary>
    private static CheckBox RememberBox(bool remember)
    {
        var box = new CheckBox { Content = L.T("sftp.password.remember", "Remember (in Windows Credential Manager)"), IsChecked = remember };
        ToolTip.SetTip(box, L.T("sftp.password.remember.tip.1", "The password is stored encrypted for your Windows account. Any program")
                            + L.T("sftp.password.remember.tip.2", "running as you can read it. Do not remember it if programs you do not trust run on the computer."));
        return box;
    }

    private void Accept() => Close(new Answer(_password.Text ?? "", _remember.IsChecked == true));

    protected override void Cancel() => Close(null);

    private static Control Body(string message, TextBox password, CheckBox remember)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(password);
        panel.Children.Add(remember);
        return panel;
    }
}
