using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Atoll.Core.Localization;
using Atoll.Core.Updates;
using Atoll.Core.Editing;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>What the row can do; the window does it.</summary>
public sealed record UpdateActions(Action Check, Action Download, Action Install, Action<string> OpenPage);

/// <summary>
/// Settings → About: one row that goes with the update of the IDE from step to step: check, download, restart. Below it,
/// what is new in the newer version.
/// </summary>
public sealed class UpdateRow : StackPanel
{
    private readonly IdeUpdater _updater;
    private readonly string _version;
    private readonly UpdateActions _actions;
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = Details.Caption("");
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Classes = { "caption", "error" } };
    private readonly WrapPanel _buttons = new() { ItemSpacing = 6, LineSpacing = 6 };
    private readonly StackPanel _notes = new() { Spacing = 7, Margin = new Thickness(0, 10, 0, 14) };
    private (UpdateStage, string?, AvailableUpdate?) _shown = ((UpdateStage)(-1), null, null);

    public UpdateRow(IdeUpdater updater, string version, UpdateActions actions)
    {
        _updater = updater;
        _version = version;
        _actions = actions;
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite); // a screen reader hears the steps

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(_title);
        text.Children.Add(_hint);
        text.Children.Add(_error);
        Children.Add(SettingsParts.Row(text, _buttons, ""));
        Children.Add(_notes);

        AttachedToVisualTree += (_, _) =>
        {
            _updater.Changed += Show;
            Show();
        };
        DetachedFromVisualTree += (_, _) => _updater.Changed -= Show;
    }

    private void Show()
    {
        var (stage, update, installer) = (_updater.Stage, _updater.Update, _updater.Installer);
        var installed = L.T("about.updates.version", "Installed version: {0}", _version);
        (_title.Text, _hint.Text) = stage switch
        {
            UpdateStage.Checking => (installed, L.T("updates.checking", "Asking GitHub…")),
            UpdateStage.Latest => (installed, L.T("updates.isLatest", "This is the latest version.")),
            UpdateStage.Available => (L.T("updates.out", "Atoll {0} is out", update!.Version), installer is null
                ? installed + ". " + L.T("updates.byHand", "This one is installed by hand, from its page.")
                : installed + ". " + L.T("updates.size", "The download is {0}; settings, plugins and open tabs stay.", HistoryRows.Size(installer.Size))),
            UpdateStage.Downloading => (L.T("updates.downloading", "Downloading Atoll {0}", update!.Version),
                L.T("updates.progress", "{0} of {1} · {2}%", HistoryRows.Size(_updater.Received), HistoryRows.Size(installer!.Size), Math.Min(100, _updater.Received * 100 / installer.Size))),
            UpdateStage.Ready => (L.T("updates.ready", "Atoll {0} is ready to install", update!.Version),
                L.T("updates.ready.hint", "Atoll closes, is updated and opens again with the same tabs. Terminals and running programs are stopped.")),
            _ => (installed, ""),
        };
        _hint.IsVisible = _hint.Text!.Length > 0;
        _error.Text = _updater.Error;
        _error.IsVisible = _updater.Error is not null;

        if (_shown == (stage, _updater.Error, update))
        {
            return; // only the progress: the button must not change under the pointer
        }

        _shown = (stage, _updater.Error, update);
        var focused = _buttons.IsKeyboardFocusWithin;
        _buttons.Children.Clear();
        switch (stage)
        {
            case UpdateStage.Available:
                if (installer is null || _updater.Error is not null)
                {
                    _buttons.Children.Add(SettingsParts.Button(L.T("updates.page", "Open the Page"), () => _actions.OpenPage(update!.PageUrl), primary: installer is null));
                }

                if (installer is not null)
                {
                    _buttons.Children.Add(SettingsParts.Button(L.T("updates.download", "Download the Update"), _actions.Download, primary: true));
                }

                break;
            case UpdateStage.Downloading:
                _buttons.Children.Add(SettingsParts.Button(L.T("updates.cancel", "Cancel"), _updater.CancelDownload));
                break;
            case UpdateStage.Ready:
                _buttons.Children.Add(SettingsParts.Button(L.T("updates.install", "Restart and Update"), _actions.Install, primary: true));
                break;
            default:
                var check = SettingsParts.Button(L.T("about.updates.now", "Check Now"), _actions.Check);
                check.IsEnabled = stage != UpdateStage.Checking;
                _buttons.Children.Add(check);
                break;
        }

        if (focused && _buttons.Children.Count > 0)
        {
            _buttons.Children[^1].Focus();
        }

        _notes.Children.Clear();
        _notes.IsVisible = update is { Notes.Length: > 0 };
        if (_notes.IsVisible)
        {
            _notes.Children.Add(new TextBlock { Text = L.T("updates.news", "New in {0}", update!.Version), FontWeight = FontWeight.SemiBold });
            MarkdownView.AddBlocks(_notes, HoverMarkdown.Parse(update.Notes), this);
        }
    }
}
