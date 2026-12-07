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
    public EditorGroupView()
    {
        InitializeComponent();
    }

    /// <summary>A press on a tab (sender: the tab's border, DataContext: the tab).</summary>
    public event EventHandler<PointerPressedEventArgs>? TabPointerPressed;

    /// <summary>The × of a tab.</summary>
    public event EventHandler<RoutedEventArgs>? TabCloseClick;

    /// <summary>"Код / Рядом / Просмотр" of a file with a pane.</summary>
    public event EventHandler<RoutedEventArgs>? PaneModeClick;

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e) => TabPointerPressed?.Invoke(sender, e);

    private void OnTabCloseClick(object? sender, RoutedEventArgs e) => TabCloseClick?.Invoke(sender, e);

    private void OnPaneModeClick(object? sender, RoutedEventArgs e) => PaneModeClick?.Invoke(sender, e);
}
