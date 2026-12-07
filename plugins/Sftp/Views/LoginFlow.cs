using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using Atoll.Sdk.UI;
using SftpPlugin.Core;
using Atoll.Core.Localization;

namespace SftpPlugin.Views;

/// <summary>
/// The questions a connection may need: the password (missing or refused) and trust in an unknown
/// or changed server key. Shared by the "Сервер" tab and uploads on save.
/// </summary>
internal sealed class LoginFlow
{
    private readonly SyncPluginEntry _plugin;

    public LoginFlow(SyncPluginEntry plugin) => _plugin = plugin;

    /// <summary>
    /// Asks for a missing or refused password and for trust in an unknown server, then tries again.
    /// Runs off the UI thread; the questions are asked on it. "Отмена" in any of them throws
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<T?> RunAsync<T>(SyncProfile profile, Func<Task<T>> operation) where T : class
    {
        string? refused = null;
        while (true)
        {
            if (profile.Auth == SyncAuth.Password && (refused is not null || _plugin.Secrets.Get(profile.SecretKey) is null))
            {
                var message = refused ?? L.T("sftp.login.passwordFor", "The password of the user {0} on {1}.", profile.User, profile.Host);
                var answer = await Dispatcher.UIThread.InvokeAsync(() =>
                    new PasswordDialog(L.T("sftp.login.title", "Sign-in: {0}", profile.Name), message, _plugin.Secrets.IsRemembered(profile.SecretKey) || refused is null)
                        .ShowDialog<PasswordDialog.Answer?>(_plugin.Host.Window));
                if (answer is null)
                {
                    throw new OperationCanceledException();
                }

                _plugin.Secrets.Set(profile.SecretKey, answer.Password, answer.Remember);
            }

            try
            {
                return await operation();
            }
            catch (UntrustedServerException ex)
            {
                if (!await Dispatcher.UIThread.InvokeAsync(() => AskTrustAsync(ex)))
                {
                    throw new OperationCanceledException();
                }
            }
            catch (LoginFailedException ex) when (profile.Auth == SyncAuth.Password)
            {
                refused = L.T("sftp.login.refused", "{0}{1}. Enter the password again.", char.ToUpper(ex.Message[0]), ex.Message[1..]);
            }
        }
    }

    public async Task<bool> AskTrustAsync(UntrustedServerException ex)
    {
        _plugin.EnsureKnownHosts();
        string title, message;
        string[] choices;
        if (ex.Trust == HostTrust.Changed)
        {
            title = L.T("sftp.login.keyChanged.title", "The Server Key Has Changed");
            message = L.T("sftp.login.keyChanged.1", "Warning: {0} shows a different key than at the previous connection.\n\n", ex.Server)
                      + L.T("sftp.login.keyChanged.2", "This happens after the server is reinstalled or the hosting moves — but a server replaced")
                      + L.T("sftp.login.keyChanged.3", "to steal the password looks the same. If you are not sure, cancel and ask the hosting.\n\n")
                      + L.T("sftp.login.keyChanged.4", "New fingerprint:\n{0}\n{1}", ex.Fingerprint, ex.Details);
            choices = [L.T("sftp.login.cancel", "Cancel"), L.T("sftp.login.trustNew", "Trust the New Key")];
        }
        else
        {
            title = L.T("sftp.login.new.title", "New Server");
            message = L.T("sftp.login.new.1", "The first connection to {0}. Compare the fingerprint with what the hosting shows (its control panel or support),", ex.Server)
                      + L.T("sftp.login.new.2", "and remember the server. The password has not been sent yet.\n\n")
                      + $"{ex.Fingerprint}\n{ex.Details}";
            choices = [L.T("sftp.login.trustConnect", "Trust and Connect"), L.T("sftp.login.cancel", "Cancel")];
        }

        var answer = await new ChoiceDialog(title, message, choices).ShowDialog<string?>(_plugin.Host.Window);
        if (answer == L.T("sftp.login.trustConnect", "Trust and Connect") || answer == L.T("sftp.login.trustNew", "Trust the New Key"))
        {
            _plugin.KnownHosts.Trust(ex.Server, ex.Fingerprint);
            return true;
        }

        return false;
    }
}
