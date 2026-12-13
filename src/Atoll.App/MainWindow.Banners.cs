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
/// window: the user can keep typing and answer when they want. One per id, and one on screen at a time —
/// the newest, usually the answer to what the user just did; the others wait behind it ("1 more" switches
/// to them) and come up when it is closed, so questions never pile up over the code.
/// </summary>
public partial class MainWindow
{
    private sealed record Banner(Control View, TaskCompletionSource<int> Answer, Button Others);

    private readonly Dictionary<string, Banner> _banners = new();

    /// <summary>Ids of the open strips, the one on screen last.</summary>
    private readonly List<string> _bannerOrder = new();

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

        // How many other strips wait; a click brings the next one up (this one waits behind it).
        var others = new Button { IsVisible = false };
        others.Classes.Add("flat");
        others.Classes.Add("small");
        others.Click += (_, _) => ShowNextBanner();
        others.Margin = new Thickness(8, 0, 0, 0);
        others.Opacity = 0.75;

        var close = new Button { Classes = { "tabClose" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        ToolTip.SetTip(close, L.T("banner.close", "Close"));
        close.Content = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 0,0 L 7,7 M 7,0 L 0,7") };
        close.Click += (_, _) => CloseBanner(id, -1);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        row.Children.Add(message);
        row.Children.Add(actions);
        var corner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        corner.Children.Add(others);
        corner.Children.Add(close);
        Grid.SetColumn(corner, 2);
        row.Children.Add(corner);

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
        _banners[id] = new Banner(view, answer, others);
        _bannerOrder.Add(id);
        ShowTopBanner();
        return answer.Task;
    }

    /// <summary>Puts the last strip of the order on screen, with how many others wait.</summary>
    private void ShowTopBanner()
    {
        BannerHost.Children.Clear();
        if (_bannerOrder.Count == 0)
        {
            BannerHost.IsVisible = false;
            return;
        }

        var top = _banners[_bannerOrder[^1]];
        var waiting = _bannerOrder.Count - 1;
        top.Others.IsVisible = waiting > 0;
        top.Others.Content = L.T("banner.position", "1 of {0} ›", waiting + 1);
        ToolTip.SetTip(top.Others, L.T("banner.others.tip", "Other questions are waiting: show the next one"));
        BannerHost.Children.Add(top.View);
        BannerHost.IsVisible = true;
    }

    /// <summary>"N more": the strip on screen goes behind the others, the next one comes up.</summary>
    private void ShowNextBanner()
    {
        if (_bannerOrder.Count < 2)
        {
            return;
        }

        var current = _bannerOrder[^1];
        _bannerOrder.RemoveAt(_bannerOrder.Count - 1);
        _bannerOrder.Insert(0, current);
        ShowTopBanner();
    }

    private void CloseBanner(string id, int result)
    {
        if (!_banners.Remove(id, out var banner))
        {
            return;
        }

        _bannerOrder.Remove(id);
        ShowTopBanner();
        banner.Answer.TrySetResult(result);
    }
}
