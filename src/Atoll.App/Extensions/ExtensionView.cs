using System;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Extensions;
using Atoll.Core.Rpc;
using Atoll.Core.Localization;

namespace Atoll.App.Extensions;

/// <summary>
/// A tab of an extension: asks for its description on opening ("view/open"), shows it, sends what the
/// user does in it ("view/event") and shows new descriptions the extension sends ("view/update").
/// </summary>
public sealed class ExtensionView : UserControl
{
    private readonly string _viewId;
    private readonly Func<ExtensionSession?> _session;
    private readonly Action<string> _setStatus;
    private readonly ViewState _state = new();
    private bool _loading;

    public ExtensionView(string viewId, Func<ExtensionSession?> session, Action<string> setStatus)
    {
        _viewId = viewId;
        _session = session;
        _setStatus = setStatus;
        Content = Caption(L.T("extension.loading", "Loading…"));
    }

    /// <summary>The extension was told it is open (and has not been told it was closed).</summary>
    public bool IsOpen { get; private set; }

    public void MarkClosed() => IsOpen = false;

    /// <summary>The process ended: the tab is asked for again when shown; with a reason it says so now.</summary>
    public void Stopped(string? error)
    {
        IsOpen = false;
        if (error is not null)
        {
            ShowError(L.T("extension.stopped", "The extension stopped: {0}", error.Split('\n')[0]), L.T("extension.restart", "Start Again"));
        }
    }

    /// <summary>Shown: asks the extension for the contents (starting it if needed). Nothing if it is already open.</summary>
    public async Task OpenAsync()
    {
        if (IsOpen || _loading || _session() is not { } session)
        {
            return;
        }

        _loading = true;
        try
        {
            var content = await session.OpenViewAsync(_viewId);
            IsOpen = true;
            Show(content);
        }
        catch (RpcException ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>New contents from the extension.</summary>
    public void Show(JsonElement content)
    {
        try
        {
            _state.Capture();
            Content = ViewRenderer.Render(ViewParser.Parse(content), _state, OnEvent);
        }
        catch (Exception ex)
        {
            ShowError(L.T("extension.showFailed", "the tab could not be shown: {0}", ex.Message));
        }
    }

    private void OnEvent(string element, string kind, object? value) => _ = SendAsync(element, kind, value);

    private async Task SendAsync(string element, string kind, object? value)
    {
        if (_session() is not { } session)
        {
            return;
        }

        try
        {
            var reply = await session.SendViewEventAsync(_viewId, element, kind, value);
            if (reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("content", out var content))
            {
                Show(content); // an extension may answer with the new contents instead of view/update
            }
        }
        catch (RpcException ex)
        {
            _setStatus(ex.Message.Split('\n')[0]);
        }
    }

    private void ShowError(string message, string? retryText = null)
    {
        var retry = new Button { Content = retryText ?? L.T("extension.retry", "Retry"), HorizontalAlignment = HorizontalAlignment.Left };
        retry.Classes.Add("small");
        retry.Click += (_, _) =>
        {
            Content = Caption(L.T("extension.loading", "Loading…"));
            _ = OpenAsync();
        };
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(12, 8) };
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap };
        text.Classes.Add("error");
        panel.Children.Add(text);
        panel.Children.Add(retry);
        Content = panel;
    }

    private static Control Caption(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(12, 8), TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("caption");
        return block;
    }
}
