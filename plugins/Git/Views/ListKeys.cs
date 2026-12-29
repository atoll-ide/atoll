using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitPlugin.Views;

/// <summary>A row of a list as a screen reader says it.</summary>
public interface ISpokenRow
{
    string Spoken { get; }

    /// <summary>A title between the rows: the arrows pass it.</summary>
    bool IsHeader => false;
}

/// <summary>
/// The lists of the plugin without a mouse: Enter does what a click does, Space what the button of the row does,
/// the menu key (Shift+F10) opens the menu of the row; every row has a name for a screen reader.
/// </summary>
internal static class ListKeys
{
    public static void Attach<TRow>(ListBox list, Action<TRow>? enter = null, Action<TRow>? space = null)
        where TRow : class, ISpokenRow
    {
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < list.ItemCount && list.Items[e.Index] is TRow row)
            {
                AutomationProperties.SetName(e.Container, row.Spoken);
                e.Container.Focusable = !row.IsHeader; // containers are reused: set both ways
            }
        };

        // On the way down: the ListBox takes Enter and Space for itself before a usual handler sees them.
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            var action = e.KeyModifiers != KeyModifiers.None ? null : e.Key switch
            {
                Key.Enter => enter,
                Key.Space => space,
                _ => null,
            };
            if (action is not null && e.Source is ListBox or ListBoxItem && list.SelectedItem is TRow { IsHeader: false } row)
            {
                e.Handled = true;
                action?.Invoke(row);
            }
        }, RoutingStrategies.Tunnel);

        // The menu belongs to the content of the row, and the key is pressed on the row around it.
        list.ContextRequested += (_, e) =>
        {
            if (!e.TryGetPosition(list, out var _) && list.SelectedItem is TRow { IsHeader: false } row
                && list.ContainerFromItem(row) is { } container
                && container.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.ContextMenu is not null) is { } owner)
            {
                e.Handled = true;
                owner.ContextMenu!.Open(owner);
            }
        };
    }

    /// <summary>The keyboard goes to the chosen row, or to the first one that is not a title.</summary>
    public static void FocusRow(ListBox list, int index = 0)
    {
        if (list.SelectedItem is null or ISpokenRow { IsHeader: true })
        {
            var rows = Enumerable.Range(0, list.ItemCount).Where(i => list.Items[i] is not ISpokenRow { IsHeader: true }).ToList();
            if (rows.Count == 0)
            {
                return;
            }

            // The nearest row at or after the place, else the last one before it.
            list.SelectedIndex = rows.Any(i => i >= index) ? rows.First(i => i >= index) : rows[^1];
        }

        list.ScrollIntoView(list.SelectedIndex);
        list.UpdateLayout();
        (list.ContainerFromIndex(list.SelectedIndex) ?? list).Focus(NavigationMethod.Directional);
    }

    /// <summary>The same after the rows were filled again and are not on the screen yet.</summary>
    public static void FocusRowLater(ListBox list, int index) =>
        Dispatcher.UIThread.Post(() => FocusRow(list, index), DispatcherPriority.Loaded);
}
