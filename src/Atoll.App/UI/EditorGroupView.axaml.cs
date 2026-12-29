using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Atoll.App.UI;

/// <summary>
/// One half of the editor area: tabs, breadcrumbs, the code editor with its pane, and the hosts for the
/// settings and plugin views. The window owns the logic; this control only reports the clicks.
/// </summary>
public partial class EditorGroupView : UserControl
{
    private const double MinWidthForPaneModes = 400;

    public EditorGroupView()
    {
        InitializeComponent();
        TabHeader.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
            {
                PlacePaneModeBar(e.NewSize.Width);
            }
        };
    }

    /// <summary>In a narrow half the "Code / Side by Side / Preview" buttons go under the tabs: next to them no tab would be seen.</summary>
    private void PlacePaneModeBar(double width)
    {
        var below = width < MinWidthForPaneModes;
        Grid.SetRow(PaneModeBar, below ? 1 : 0);
        Grid.SetColumn(PaneModeBar, below ? 0 : 2);
        Grid.SetColumnSpan(PaneModeBar, below ? 3 : 1);
        PaneModeBar.HorizontalAlignment = below ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Right;
    }

    /// <summary>A press on a tab (sender: the tab's border, DataContext: the tab).</summary>
    public event EventHandler<PointerPressedEventArgs>? TabPointerPressed;

    /// <summary>A screen reader opens the tab.</summary>
    public event EventHandler<RoutedEventArgs>? TabInvoked;

    /// <summary>The × of a tab.</summary>
    public event EventHandler<RoutedEventArgs>? TabCloseClick;

    /// <summary>"Код / Рядом / Просмотр" of a file with a pane.</summary>
    public event EventHandler<RoutedEventArgs>? PaneModeClick;

    /// <summary>The button with the list of all tabs.</summary>
    public event EventHandler<RoutedEventArgs>? TabListClick;

    /// <summary>The list button is there while the tabs do not fit (counting the room the button itself takes).</summary>
    public void UpdateTabListButton()
    {
        var room = TabScroll.Viewport.Width + (TabListButton.IsVisible ? TabListButton.Bounds.Width + TabListButton.Margin.Left + TabListButton.Margin.Right : 0);
        TabListButton.IsVisible = TabScroll.Extent.Width > room + 0.5;
    }

    private void OnTabListClick(object? sender, RoutedEventArgs e) => TabListClick?.Invoke(sender, e);

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e) => TabPointerPressed?.Invoke(sender, e);

    private void OnTabInvoked(object? sender, RoutedEventArgs e) => TabInvoked?.Invoke(sender, e);

    private void OnTabCloseClick(object? sender, RoutedEventArgs e) => TabCloseClick?.Invoke(sender, e);

    private void OnPaneModeClick(object? sender, RoutedEventArgs e) => PaneModeClick?.Invoke(sender, e);
}
