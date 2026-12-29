using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Atoll.Sdk.UI;
using Atoll.App.Editor;
using Atoll.Core.Extensions;
using Atoll.Core.Localization;

namespace Atoll.App.Extensions;

/// <summary>
/// What a tab remembers between two descriptions from the extension: expanded tree rows, text being
/// typed, the selected row and the scroll position of lists — so an update does not throw them away.
/// </summary>
public sealed class ViewState
{
    public readonly HashSet<string> Expanded = new();

    /// <summary>Tree rows seen before: "expanded" from the extension counts only the first time (then the user decides).</summary>
    public readonly HashSet<string> Known = new();
    public readonly Dictionary<string, string> Selected = new();
    public readonly Dictionary<string, double> ScrollOffsets = new();

    /// <summary>Input id → (what the extension last sent, what the user has typed).</summary>
    public readonly Dictionary<string, (string FromExtension, string Typed)> Inputs = new();

    internal readonly Dictionary<string, ListBox> Lists = new();

    /// <summary>Before a new description is drawn: remember where the lists are scrolled.</summary>
    public void Capture()
    {
        foreach (var (id, list) in Lists)
        {
            if (list.FindDescendantOfType<ScrollViewer>() is { } scroll)
            {
                ScrollOffsets[id] = scroll.Offset.Y;
            }
        }

        Lists.Clear();
    }
}

/// <summary>Turns an extension's description of a tab (<see cref="ViewNode"/>) into the IDE's own controls.</summary>
public static class ViewRenderer
{
    /// <param name="onEvent">(element id, kind, value) for what the user does in the tab.</param>
    public static Control Render(ViewNode root, ViewState state, Action<string, string, object?> onEvent)
    {
        var context = new Context(state, onEvent);

        // A list or tree that is the whole tab, or the last child of a vertical stack, fills the rest of it
        // and scrolls by itself (so long lists are virtualized); everything else scrolls together.
        if (root is ListNode list)
        {
            return Padded(context.List(list));
        }

        if (root is StackNode { Horizontal: false, Children.Count: > 0 } stack && stack.Children[^1] is ListNode last)
        {
            var dock = new DockPanel { LastChildFill = true };
            var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var child in stack.Children.Take(stack.Children.Count - 1))
            {
                top.Children.Add(context.Node(child));
            }

            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            dock.Children.Add(context.List(last));
            return Padded(dock);
        }

        return new ScrollViewer { Content = Padded(context.Node(root)) };
    }

    private static Control Padded(Control control)
    {
        control.Margin = new Thickness(10, 6, 6, 6);
        return control;
    }

    private sealed class Context
    {
        private readonly ViewState _state;
        private readonly Action<string, string, object?> _onEvent;

        public Context(ViewState state, Action<string, string, object?> onEvent)
        {
            _state = state;
            _onEvent = onEvent;
        }

        public Control Node(ViewNode node) => node switch
        {
            StackNode s => Stack(s),
            TextNode t => Text(t),
            ButtonNode b => Button(b),
            ListNode l => List(l),
            InputNode i => Input(i),
            CheckboxNode c => Checkbox(c),
            SeparatorNode => Res(new Border { Height = 1, Margin = new Thickness(0, 2) }, Border.BackgroundProperty, "Ide.Border"),
            ProgressNode p => Progress(p),
            _ => new TextBlock(),
        };

        private Control Stack(StackNode stack)
        {
            var panel = new StackPanel
            {
                Orientation = stack.Horizontal ? Orientation.Horizontal : Orientation.Vertical,
                Spacing = stack.Horizontal ? 6 : 8,
            };
            foreach (var child in stack.Children)
            {
                var control = Node(child);
                if (stack.Horizontal)
                {
                    control.VerticalAlignment = VerticalAlignment.Center;
                }

                panel.Children.Add(control);
            }

            return panel;
        }

        private static Control Text(TextNode text)
        {
            TextBlock block = text.Style == TextStyles.Code
                ? new SelectableTextBlock { FontFamily = MarkdownView.CodeFont }
                : new TextBlock();
            block.Text = text.Text;
            block.TextWrapping = TextWrapping.Wrap;
            switch (text.Style)
            {
                case TextStyles.Title:
                    block.FontWeight = FontWeight.SemiBold;
                    Res(block, TextBlock.FontSizeProperty, "Ide.FontSizeMedium");
                    break;
                case TextStyles.Caption:
                    block.Classes.Add("caption");
                    break;
                case TextStyles.Error:
                    block.Classes.Add("error");
                    break;
            }

            return block;
        }

        private Control Button(ButtonNode node)
        {
            var button = new Button { Content = node.Label, IsEnabled = node.Enabled, HorizontalAlignment = HorizontalAlignment.Left };
            button.Classes.Add("small");
            if (node.Primary)
            {
                button.Classes.Add("primary");
            }

            button.Click += (_, _) => _onEvent(node.Id, "click", null);
            return button;
        }

        private Control Input(InputNode node)
        {
            // The user's unsent text survives an update, unless the extension changed the value itself.
            var text = node.Value;
            if (_state.Inputs.TryGetValue(node.Id, out var known) && known.FromExtension == node.Value)
            {
                text = known.Typed;
            }

            _state.Inputs[node.Id] = (node.Value, text);
            var box = new TextBox { Text = text, PlaceholderText = node.Placeholder, MinWidth = 160 };
            box.Classes.Add("sideInput");
            box.TextChanged += (_, _) => _state.Inputs[node.Id] = (node.Value, box.Text ?? "");
            void Submit() => _onEvent(node.Id, "submit", box.Text ?? "");
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    Submit();
                }
            };

            if (node.SubmitLabel is not { Length: > 0 } label)
            {
                return box;
            }

            var button = new Button { Content = label };
            button.Classes.Add("small");
            button.Click += (_, _) => Submit();
            var row = new DockPanel();
            DockPanel.SetDock(button, Dock.Right);
            button.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(button);
            row.Children.Add(box);
            return row;
        }

        private Control Checkbox(CheckboxNode node)
        {
            var box = new CheckBox { Content = node.Label, IsChecked = node.Checked };
            box.IsCheckedChanged += (_, _) => _onEvent(node.Id, "toggle", box.IsChecked == true);
            return box;
        }

        private static Control Progress(ProgressNode node)
        {
            var bar = new ProgressBar { Height = 4, MinHeight = 4, Minimum = 0, Maximum = 1, IsIndeterminate = node.Value is null, Value = node.Value ?? 0 };
            if (node.Label is not { Length: > 0 } label)
            {
                return bar;
            }

            var panel = new StackPanel { Spacing = 4 };
            var caption = new TextBlock { Text = label };
            caption.Classes.Add("caption");
            panel.Children.Add(caption);
            panel.Children.Add(bar);
            return panel;
        }

        // ---------- Lists and trees ----------

        public Control List(ListNode node)
        {
            var rows = new List<FlatRow>();
            Flatten(node, node.Rows, 0, rows);

            var list = new ListBox { ItemsSource = rows, ItemTemplate = RowTemplate(node) };
            list.Classes.Add("tree");
            _state.Lists[node.Id] = list;

            if (_state.Selected.TryGetValue(node.Id, out var selected) && rows.FirstOrDefault(r => r.Row.Id == selected) is { } again)
            {
                list.SelectedItem = again;
            }

            // On the way down: the ListBox takes Enter for itself before a usual handler sees it.
            list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Enter && e.Source is (ListBox or ListBoxItem) && list.SelectedItem is FlatRow row)
                {
                    e.Handled = true;
                    Select(node, row);
                }
            }, RoutingStrategies.Tunnel);

            if (_state.ScrollOffsets.TryGetValue(node.Id, out var offset) && offset > 0)
            {
                list.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (list.FindDescendantOfType<ScrollViewer>() is { } scroll)
                    {
                        scroll.Offset = new Vector(scroll.Offset.X, offset);
                    }
                }, DispatcherPriority.Loaded);
            }

            if (node.Total <= node.Rows.Count + node.Rows.Sum(CountChildren))
            {
                return list;
            }

            // Cut by the limit: say so under the list.
            var dock = new DockPanel();
            var note = new TextBlock { Text = L.T("extension.firstRows", "Showing the first {0} of {1}", ViewParser.MaxRows, node.Total), Margin = new Thickness(6, 4) };
            note.Classes.Add("caption");
            DockPanel.SetDock(note, Dock.Bottom);
            dock.Children.Add(note);
            dock.Children.Add(list);
            return dock;
        }

        private static int CountChildren(RowNode row) => row.Children.Count + row.Children.Sum(CountChildren);

        private void Flatten(ListNode list, IReadOnlyList<RowNode> rows, int depth, List<FlatRow> into)
        {
            foreach (var row in rows)
            {
                var key = $"{list.Id}/{row.Id}";
                if (_state.Known.Add(key) && row.Expanded)
                {
                    _state.Expanded.Add(key);
                }

                var expanded = row.HasChildren && _state.Expanded.Contains(key);
                into.Add(new FlatRow(row, depth, expanded, list.IsTree));
                if (expanded)
                {
                    Flatten(list, row.Children, depth + 1, into);
                }
            }
        }

        private void Select(ListNode list, FlatRow row)
        {
            _state.Selected[list.Id] = row.Row.Id;
            _onEvent(list.Id, "select", row.Row.Id);
        }

        /// <summary>Opens or closes a tree row: drawn again from the same data; children not sent yet are asked for.</summary>
        private void Toggle(ListNode list, FlatRow row, ListBox box)
        {
            var key = $"{list.Id}/{row.Row.Id}";
            if (!_state.Expanded.Remove(key))
            {
                _state.Expanded.Add(key);
                if (row.Row.Children.Count == 0)
                {
                    _onEvent(list.Id, "expand", row.Row.Id); // the extension answers with the children
                    return;
                }
            }

            var rows = new List<FlatRow>();
            Flatten(list, list.Rows, 0, rows);
            box.ItemsSource = rows;
            box.SelectedItem = rows.FirstOrDefault(r => r.Row.Id == row.Row.Id);
        }

        private IDataTemplate RowTemplate(ListNode list) => new FuncDataTemplate<FlatRow>((row, _) =>
        {
            if (row is null)
            {
                return new TextBlock();
            }

            var line = new DockPanel { Height = double.NaN };
            Res(line, Layoutable.MinHeightProperty, "Ide.RowHeight");

            // Actions on the right.
            if (row.Row.Actions.Count > 0)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
                foreach (var action in row.Row.Actions)
                {
                    var button = new Button { Content = action.Label, Padding = new Thickness(6, 1) };
                    button.Classes.Add("flat");
                    var actionId = action.Id;
                    button.Click += (_, e) =>
                    {
                        e.Handled = true;
                        _onEvent(list.Id, "action", new { row = row.Row.Id, action = actionId });
                    };
                    actions.Children.Add(button);
                }

                DockPanel.SetDock(actions, Dock.Right);
                line.Children.Add(actions);
            }

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(row.Depth * 14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (row.InTree)
            {
                // Folds: a drawn chevron; a leaf keeps the same space so the names line up.
                content.Children.Add(row.Row.HasChildren ? Atoll.Sdk.UI.Icons.Folding(row.Expanded) : new Panel { Width = 10 });
            }

            if (row.Row.Badge is { Length: > 0 } badge)
            {
                var label = Res(Res(new TextBlock { Text = badge, FontWeight = FontWeight.SemiBold }, TextBlock.FontSizeProperty, "Ide.FontSizeSmall"),
                    TextBlock.ForegroundProperty, "Ide.Accent");
                var chip = Res(new Border
                {
                    Padding = new Thickness(5, 0),
                    CornerRadius = new CornerRadius(3),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = label,
                }, Border.BackgroundProperty, "Ide.Surface2");
                content.Children.Add(chip);
            }

            content.Children.Add(new TextBlock { Text = row.Row.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            if (row.Row.Description is { Length: > 0 } description)
            {
                var muted = new TextBlock { Text = description, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                muted.Classes.Add("caption");
                content.Children.Add(muted);
            }

            line.Children.Add(content);
            var hit = new Border { Background = Brushes.Transparent, Child = line };
            if (row.Row.ToolTip is { Length: > 0 } tip)
            {
                ToolTip.SetTip(hit, tip);
            }

            hit.Tapped += (_, _) =>
            {
                var box = hit.FindAncestorOfType<ListBox>();
                if (row.Row.HasChildren && box is not null)
                {
                    Toggle(list, row, box);
                }

                Select(list, row);
            };
            return hit;
        }, supportsRecycling: false);
    }

    private sealed record FlatRow(RowNode Row, int Depth, bool Expanded, bool InTree);

    /// <summary>A property that follows a theme resource (changes with the theme and density).</summary>
    private static T Res<T>(T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }
}
