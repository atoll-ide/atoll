using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.Core.Localization;

namespace Atoll.Sdk.UI;

/// <summary>
/// Base of the IDE's small modal dialogs: one island-colored window without the system title bar
/// (same chrome as the main window: BorderOnly + extended client area, so Windows still draws the
/// rounded corners and the shadow). Title and a close button on top, content, buttons on the right.
/// The window is dragged by any empty spot.
/// </summary>
public abstract class IdeDialog : Window
{
    private readonly StackPanel _buttons;

    protected IdeDialog(string title, Control content)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        FontSize = this.TryFindResource("Ide.FontSize", out var fontSize) && fontSize is double size ? size : 13;

        if (this.TryFindResource("Ide.IslandBg", out var background) && background is IBrush bg)
        {
            Background = bg;
        }
        if (this.TryFindResource("Ide.Text", out var foreground) && foreground is IBrush fg)
        {
            Foreground = fg;
        }

        var close = new Button
        {
            Classes = { "icon" },
            Width = 24,
            Height = 24,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, -4, -8, 0),
            Content = new Path { Data = Geometry.Parse("M 0,0 L 8,8 M 8,0 L 0,8") },
        };
        ToolTip.SetTip(close, L.T("find.close", "Close (Esc)"));
        close.Click += (_, _) => Cancel();

        var heading = new TextBlock
        {
            Text = title,
            FontSize = FontSize + 1,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(heading);

        _buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0),
        };

        var layout = new StackPanel { MinWidth = 340, MaxWidth = 460 };
        layout.Children.Add(header);
        layout.Children.Add(content);
        layout.Children.Add(_buttons);

        Content = new Border
        {
            // Transparent (not null) so presses on empty spots reach the drag handler.
            Background = Brushes.Transparent,
            Padding = new Thickness(22, 18, 22, 18),
            Child = layout,
        };

        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
            {
                BeginMoveDrag(e);
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
        };
    }

    /// <summary>Wrapped body text of a dialog; links in it can be clicked.</summary>
    protected static TextBlock Message(string text) => new LinkTextBlock(text) { LineHeight = 19 };

    /// <summary>Adds a button to the right-hand row. The primary one is filled with the accent color.</summary>
    protected Button AddButton(string text, bool primary, System.Action onClick)
    {
        var button = new Button { Content = text, Classes = { "dialog" } };
        if (primary)
        {
            button.Classes.Add("primary");
        }

        button.Click += (_, _) => onClick();
        _buttons.Children.Add(button);
        return button;
    }

    /// <summary>Esc, the close button.</summary>
    protected abstract void Cancel();
}
