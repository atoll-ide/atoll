using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.App;

/// <summary>
/// Strips above the editor that ask or offer something (install a server, enable a plugin) without a
/// window: the user can keep typing and answer when they want. One per id; the newest is on top.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, (Control View, TaskCompletionSource<int> Answer)> _banners = new();

    Task<int> IIdeHost.ShowBannerAsync(string id, string text, IReadOnlyList<string> buttons, string? details) =>
        ShowBanner(id, text, buttons, details);

    void IIdeHost.CloseBanner(string id) => CloseBanner(id, -1);

    private Task<int> ShowBanner(string id, string text, IReadOnlyList<string> buttons, string? details = null)
    {
        CloseBanner(id, -1);
        var answer = new TaskCompletionSource<int>();

        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i] };
            // The first is the answer the strip suggests; the others are flat, text-only buttons.
            if (i == 0)
            {
                button.Classes.Add("primary");
            }
            else
            {
                button.Classes.Add("flat");
                button.Classes.Add("small");
            }
            button.Click += (_, _) => CloseBanner(id, index);
            actions.Children.Add(button);
        }

        TextBlock? more = null;
        if (!string.IsNullOrEmpty(details))
        {
            more = new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 6, 0, 2) };
            more.Classes.Add("caption");
            var toggle = new Button { Content = L.T("banner.more", "More") };
            toggle.Classes.Add("flat");
            toggle.Classes.Add("small");
            toggle.Click += (_, _) =>
            {
                more.IsVisible = !more.IsVisible;
                toggle.Content = more.IsVisible ? L.T("banner.less", "Hide") : L.T("banner.more", "More");
            };
            actions.Children.Add(toggle);
        }

        var close = new Button { Classes = { "tabClose" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        ToolTip.SetTip(close, L.T("banner.close", "Close"));
        close.Content = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 0,0 L 7,7 M 7,0 L 0,7") };
        close.Click += (_, _) => CloseBanner(id, -1);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        row.Children.Add(message);
        row.Children.Add(actions);
        Grid.SetColumn(close, 2);
        row.Children.Add(close);

        // Buttons next to the text; in a narrow half of the editor, under it (the text would be a column of letters).
        void PlaceActions(bool below)
        {
            Grid.SetRow(actions, below ? 1 : 0);
            Grid.SetColumn(actions, below ? 0 : 1);
            Grid.SetColumnSpan(actions, below ? 2 : 1);
            actions.Margin = below ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
        }

        PlaceActions(below: false);
        row.SizeChanged += (_, e) =>
        {
            actions.Measure(Size.Infinity);
            var below = e.NewSize.Width - actions.DesiredSize.Width - 40 < 280;
            if (below != (Grid.GetRow(actions) == 1))
            {
                PlaceActions(below);
            }
        };

        var content = new StackPanel();
        content.Children.Add(row);
        if (more is not null)
        {
            content.Children.Add(more);
        }

        var view = new Border { Child = content };
        view.Classes.Add("banner");
        _banners[id] = (view, answer);
        BannerHost.Children.Insert(0, view);
        BannerHost.IsVisible = true;
        return answer.Task;
    }

    private void CloseBanner(string id, int result)
    {
        if (!_banners.Remove(id, out var banner))
        {
            return;
        }

        BannerHost.Children.Remove(banner.View);
        BannerHost.IsVisible = BannerHost.Children.Count > 0;
        banner.Answer.TrySetResult(result);
    }
}
