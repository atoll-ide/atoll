using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using Atoll.Sdk.UI;
using SftpPlugin.Core;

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
                var message = refused ?? $"Пароль пользователя {profile.User} на {profile.Host}.";
                var answer = await Dispatcher.UIThread.InvokeAsync(() =>
                    new PasswordDialog($"Вход: {profile.Name}", message, _plugin.Secrets.IsRemembered(profile.SecretKey) || refused is null)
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
                refused = $"{char.ToUpper(ex.Message[0])}{ex.Message[1..]}. Введите пароль ещё раз.";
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
            title = "Ключ сервера изменился";
            message = $"Внимание: {ex.Server} показывает не тот ключ, что при прошлом подключении.\n\n"
                      + "Так бывает после переустановки сервера или переезда хостинга — но так же выглядит и подмена сервера, "
                      + "чтобы перехватить пароль. Если не уверены, отмените и спросите хостинг.\n\n"
                      + $"Новый отпечаток:\n{ex.Fingerprint}\n{ex.Details}";
            choices = ["Отмена", "Доверять новому ключу"];
        }
        else
        {
            title = "Новый сервер";
            message = $"Первое подключение к {ex.Server}. Сверьте отпечаток с тем, что показывает хостинг (панель управления или поддержка), "
                      + "и запомните сервер. Пароль ещё не отправлен.\n\n"
                      + $"{ex.Fingerprint}\n{ex.Details}";
            choices = ["Доверять и подключиться", "Отмена"];
        }

        var answer = await new ChoiceDialog(title, message, choices).ShowDialog<string?>(_plugin.Host.Window);
        if (answer is "Доверять и подключиться" or "Доверять новому ключу")
        {
            _plugin.KnownHosts.Trust(ex.Server, ex.Fingerprint);
            return true;
        }

        return false;
    }
}
