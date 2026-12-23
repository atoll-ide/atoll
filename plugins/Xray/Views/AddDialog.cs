using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using Atoll.Core.Localization;
using Atoll.Core.Network;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using XrayPlugin.Core;

namespace XrayPlugin.Views;

/// <summary>What was added: servers, and the subscription they came from, if it was one.</summary>
internal sealed record Added(XraySubscription? Subscription, SubscriptionContent Content);

/// <summary>Paste links, a subscription's address or a config, or take a config from a file. Gives <see cref="Added"/>, or null when cancelled.</summary>
internal sealed class AddDialog : IdeDialog
{
    private const int MaxFileSize = 5 * 1024 * 1024;

    private readonly TextBox _text;
    private readonly TextBlock _problem;
    private readonly CancellationTokenSource _closed = new();
    private readonly Button _ok;
    private string? _fileName;

    public AddDialog()
        : this(
            new TextBox
            {
                Classes = { "sideInput" }, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150,
                VerticalContentAlignment = VerticalAlignment.Top, PlaceholderText = "https://…   vless://…",
            },
            new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false })
    {
    }

    private AddDialog(TextBox text, TextBlock problem)
        : base(L.T("xray.add.title", "Add a Server"), Body(text, problem))
    {
        _text = text;
        _problem = problem;
        AddButton(L.T("xray.add.file", "From a File…"), primary: false, PickFile);
        _ok = AddButton(L.T("xray.add.ok", "Add"), primary: true, Accept);
        Closed += (_, _) => _closed.Cancel();
        AddButton(L.T("dialog.cancel", "Cancel"), primary: false, Cancel);
        Opened += (_, _) => _text.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                Accept();
            }
        };
    }

    private static Control Body(TextBox text, TextBlock problem)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Message(L.T("xray.add.text", "A subscription address (https://…), links (vless, vmess, trojan, ss), one per line, or an Xray client config (JSON):")));
        body.Children.Add(text);
        body.Children.Add(problem);
        body.Children.Add(new TextBlock
        {
            Classes = { "caption" }, TextWrapping = TextWrapping.Wrap,
            Text = L.T("xray.add.hint", "Kept encrypted on this computer; the key is in Windows Credential Manager."),
        });
        return body;
    }

    private async void PickFile()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("xray.add.pick", "Xray config or a file with links"),
                FileTypeFilter = [new FilePickerFileType("JSON, TXT") { Patterns = ["*.json", "*.jsonc", "*.txt"] }, FilePickerFileTypes.All],
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
            {
                return;
            }

            if (new FileInfo(path).Length > MaxFileSize)
            {
                Show(L.T("xray.add.tooBig", "The file is too big for a config"));
                return;
            }

            _text.Text = await File.ReadAllTextAsync(path);
            _fileName = Path.GetFileNameWithoutExtension(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Show(ex.Message);
        }
    }

    private async void Accept()
    {
        if (!_ok.IsEnabled)
        {
            return;
        }

        var text = (_text.Text ?? "").Trim();
        _ok.IsEnabled = false;
        try
        {
            if (!SubscriptionReader.IsAddress(text))
            {
                Close(new Added(null, new SubscriptionContent(null, XrayConfig.Import(text, _fileName), 0)));
                return;
            }

            Show(L.T("xray.sub.reading", "Reading the subscription…"));
            using var http = new HttpClient(IdeProxy.CreateHandler());
            var content = await SubscriptionReader.FetchAsync(http, text, _closed.Token);
            Close(new Added(new XraySubscription(Guid.NewGuid().ToString("N"), content.Title ?? new Uri(text).Host, text), content));
        }
        catch (FormatException ex)
        {
            Show(ex.Message);
        }
        catch (OperationCanceledException)
        {
            // The window was closed meanwhile.
        }
        finally
        {
            _ok.IsEnabled = true;
        }
    }

    private void Show(string problem)
    {
        _problem.Text = problem;
        _problem.IsVisible = true;
    }

    protected override void Cancel() => Close((Added?)null);
}
