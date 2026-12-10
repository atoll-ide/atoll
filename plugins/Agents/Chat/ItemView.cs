using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using AgentsPlugin.Acp;
using Atoll.Core.Editing;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.Core.Localization;
using IconPath = Avalonia.Controls.Shapes.Path;

namespace AgentsPlugin.Chat;

/// <summary>Small pieces the chat is drawn with: icons, theme brushes, Russian plurals.</summary>
internal static class Ui
{
    public static readonly FontFamily CodeFont = MarkdownView.CodeFont;

    /// <summary>
    /// A line icon of <see cref="Icons"/> at the given size, in a theme color (follows the theme). Drawn in its
    /// 24×24 box and scaled as a whole, so small marks (the dots of "more") keep their place and proportions.
    /// </summary>
    public static Control Icon(string data, double size = 14, string brush = "Ide.TextMuted")
    {
        var path = new IconPath
        {
            Data = Geometry.Parse(data),
            StrokeThickness = 1.7 * 24 / size,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        Bind(path, IconPath.StrokeProperty, brush);
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A theme brush that follows theme changes.</summary>
    public static void Bind(AvaloniaObject target, AvaloniaProperty property, string brush)
    {
        if (target is StyledElement element)
        {
            target[!property] = element.GetResourceObservable(brush).ToBinding();
        }
    }

    /// <summary>1 команда, 2 команды, 5 команд.</summary>
    /// <summary>"0,4 с", "12 с", "1 мин 5 с".</summary>
    public static string Duration(TimeSpan time) =>
        time.TotalSeconds < 10 ? L.T("agents.time.short", "{0:0.0} s", time.TotalSeconds)
        : time.TotalSeconds < 60 ? L.T("agents.time.seconds", "{0:0} s", time.TotalSeconds)
        : L.T("agents.time.minutes", "{0} min {1} s", (int)time.TotalMinutes, time.Seconds);

    /// <summary>A flat button over the whole width with content on the left: the header of a fold.</summary>
    public static Button FoldButton(Control content) => new()
    {
        Classes = { "flat" },
        Padding = new Thickness(4, 3),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Content = content,
    };

    /// <summary>A chevron that points down when its section is open.</summary>
    public static Control Chevron() => Icon(Icons.Chevron, 10);

    public static void Turn(Control chevron, bool open) => chevron.RenderTransform = open ? new RotateTransform(90) : null;
}

/// <summary>How one entry of the conversation is drawn, and redrawn when it changes.</summary>
internal abstract class ItemView
{
    public abstract Control Control { get; }

    public abstract void Update();

    /// <summary>The animation tick while a turn runs (dots of a running step).</summary>
    public virtual void Tick(int frame)
    {
    }
}

/// <summary>The user's message: a bubble on the right with what was attached under it.</summary>
internal sealed class UserMessageView : ItemView
{
    public UserMessageView(TextItem item)
    {
        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(new SelectableTextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap });
        if (item.Attachments.Count > 0)
        {
            var attachments = new WrapPanel();
            foreach (var name in item.Attachments)
            {
                var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 8, 0) };
                chip.Children.Add(Ui.Icon(name == L.T("agents.selection", "selection") ? Icons.Edit : Icons.File, 12));
                chip.Children.Add(new TextBlock { Classes = { "caption" }, Text = name });
                attachments.Children.Add(chip);
            }

            content.Children.Add(attachments);
        }

        var bubble = new Border
        {
            Padding = new Thickness(10, 7),
            CornerRadius = new CornerRadius(10, 10, 2, 10),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(36, 6, 0, 2),
            Child = content,
        };
        Ui.Bind(bubble, Border.BackgroundProperty, "Ide.AccentSoft");
        Control = bubble;
    }

    public override Control Control { get; }

    public override void Update()
    {
    }
}

/// <summary>
/// The agent's answer as markdown: lists, code with the editor's colors, links to files that open them.
/// While it streams in, it is redrawn at most a few times a second.
/// </summary>
internal sealed class AgentMessageView : ItemView
{
    private readonly TextItem _item;
    private readonly StackPanel _blocks = new() { Spacing = 6 };
    private readonly Func<string, bool> _openLink;
    private readonly StyledElement _resources;
    private bool _scheduled;
    private string? _shown;

    public AgentMessageView(TextItem item, StyledElement resources, Func<string, bool> openLink)
    {
        _item = item;
        _resources = resources;
        _openLink = openLink;
        Control = new Border { Padding = new Thickness(2, 2, 2, 0), Child = _blocks };
        Render();
    }

    public override Control Control { get; }

    public override void Update()
    {
        if (_scheduled)
        {
            return;
        }

        _scheduled = true;
        DispatcherTimer.RunOnce(() =>
        {
            _scheduled = false;
            Render();
        }, TimeSpan.FromMilliseconds(80));
    }

    /// <summary>Draws the text again (the theme changed).</summary>
    public void Redraw()
    {
        _shown = null;
        Render();
    }

    private void Render()
    {
        var text = _item.Text.Trim();
        if (text == _shown)
        {
            return;
        }

        _shown = text;
        _blocks.Children.Clear();
        MarkdownView.AddBlocks(_blocks, HoverMarkdown.Parse(text, localLinks: true), _resources, null, _openLink);
    }
}

/// <summary>The agent's reasoning: one muted line "Размышления", unfolding to the text.</summary>
internal sealed class ThoughtView : ItemView
{
    private readonly TextItem _item;
    private readonly TextBlock _label = new() { Classes = { "caption" }, Text = L.T("agents.thoughts", "Thoughts"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(18, 0, 4, 4) };
    private readonly Control _chevron = Ui.Chevron();

    public ThoughtView(TextItem item)
    {
        _item = item;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        header.Children.Add(_chevron);
        header.Children.Add(_label);
        var button = Ui.FoldButton(header);
        button.Click += (_, _) =>
        {
            _text.IsVisible = !_text.IsVisible;
            Ui.Turn(_chevron, _text.IsVisible);
        };
        var panel = new StackPanel();
        panel.Children.Add(button);
        panel.Children.Add(_text);
        Control = panel;
        Update();
    }

    public override Control Control { get; }

    public override void Update() => _text.Text = _item.Text.Trim();
}

/// <summary>
/// Steps the agent took one after another (commands, reads, edits) as one line — "Выполнил 3 команды ✓ 1,2 с" —
/// unfolding to the steps, each unfolding to its output.
/// </summary>
internal sealed class ToolGroupView : ItemView
{
    private readonly List<ToolRow> _rows = new();
    private readonly StackPanel _list = new() { Spacing = 1, IsVisible = false, Margin = new Thickness(14, 0, 0, 2) };
    private readonly Control _chevron = Ui.Chevron();
    private readonly ContentControl _icon = new();
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _state = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Stopwatch _time = Stopwatch.StartNew();
    private int _frame;

    public ToolGroupView()
    {
        var header = new DockPanel();
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        left.Children.Add(_chevron);
        left.Children.Add(_icon);
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(_state, Dock.Right);
        header.Children.Add(left);
        header.Children.Add(_state);
        _label.Margin = new Thickness(6, 0);
        header.Children.Add(_label);
        var button = Ui.FoldButton(header);
        button.Click += (_, _) =>
        {
            _list.IsVisible = !_list.IsVisible;
            Ui.Turn(_chevron, _list.IsVisible);
        };
        var panel = new StackPanel();
        panel.Children.Add(button);
        panel.Children.Add(_list);
        Control = panel;
    }

    public override Control Control { get; }

    public void Add(ToolCallItem item)
    {
        var row = new ToolRow(item);
        _rows.Add(row);
        _list.Children.Add(row.Control);
        if (Running)
        {
            _time.Start();
        }

        Update();
    }

    public bool Contains(ToolCallItem item) => _rows.Any(r => r.Item == item);

    private bool Running => _rows.Any(r => r.Item.Status is ToolCallStatus.Pending or ToolCallStatus.InProgress);

    public override void Update()
    {
        foreach (var row in _rows)
        {
            row.Update();
        }

        var running = Running;
        if (!running && _time.IsRunning)
        {
            _time.Stop();
        }

        var kinds = _rows.Select(r => r.Item.Kind).Distinct().ToList();
        var kind = kinds.Count == 1 ? kinds[0] : "other";
        _icon.Content = Ui.Icon(ToolRow.IconOf(kind));
        _label.Text = Describe(kind, _rows.Count, running);
        var failed = _rows.Count(r => r.Item.Status == ToolCallStatus.Failed);
        if (running)
        {
            StatusMarks.Set(_state, null, new string('·', _frame % 3 + 1).PadRight(3));
        }
        else
        {
            StatusMarks.Set(_state, failed > 0 ? StatusMarks.Failed : StatusMarks.Done,
                failed > 0 ? $" {failed}  {Ui.Duration(_time.Elapsed)}" : $"  {Ui.Duration(_time.Elapsed)}");
        }
        _state.ClearValue(TextBlock.ForegroundProperty);
        if (failed > 0 && !running)
        {
            Ui.Bind(_state, TextBlock.ForegroundProperty, "Ide.Error");
        }
    }

    public override void Tick(int frame)
    {
        _frame = frame;
        if (Running)
        {
            Update();
        }
    }

    private static string Describe(string kind, int count, bool running) => (kind, running) switch
    {
        ("execute", true) => L.Plural("agents.step.running.execute", count, "Running a command", "Running commands ({0})"),
        ("execute", false) => L.Plural("agents.step.done.execute", count, "Ran {0} command", "Ran {0} commands"),
        ("read", true) => L.T("agents.step.running.read", "Reading files"),
        ("read", false) => L.Plural("agents.step.done.read", count, "Read {0} file", "Read {0} files"),
        ("edit", true) => L.T("agents.step.running.edit", "Editing files"),
        ("edit", false) => L.Plural("agents.step.done.edit", count, "Changed {0} file", "Changed {0} files"),
        ("search", true) => L.T("agents.step.running.search", "Searching"),
        ("search", false) => L.Plural("agents.step.done.search", count, "Search: {0} query", "Search: {0} queries"),
        ("fetch", true) => L.T("agents.step.running.fetch", "Loading from the web"),
        ("fetch", false) => L.Plural("agents.step.done.fetch", count, "Loaded {0} page", "Loaded {0} pages"),
        (_, true) => L.T("agents.step.running.other", "Working"),
        _ => L.Plural("agents.step.done.other", count, "{0} action", "{0} actions"),
    };
}

/// <summary>One step in a group: its icon and title, unfolding to what it printed.</summary>
internal sealed class ToolRow
{
    private readonly ContentControl _icon = new();
    private readonly TextBlock _title = new TextBlock { FontFamily = Ui.CodeFont, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.WithFontSize(UiFont.Medium);
    private readonly TextBlock _mark = new() { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly SelectableTextBlock _output = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = Ui.CodeFont }.WithFontSize(UiFont.Medium);
    private readonly Border _outputBox;

    public ToolRow(ToolCallItem item)
    {
        Item = item;
        var header = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        DockPanel.SetDock(_mark, Dock.Right);
        header.Children.Add(_icon);
        header.Children.Add(_mark);
        _title.Margin = new Thickness(6, 0);
        header.Children.Add(_title);
        var button = Ui.FoldButton(header);
        _outputBox = new Border
        {
            Classes = { "surface" },
            Padding = new Thickness(8, 6),
            Margin = new Thickness(20, 2, 0, 4),
            IsVisible = false,
            Child = new ScrollViewer { MaxHeight = 220, Content = _output, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
        button.Click += (_, _) => _outputBox.IsVisible = !_outputBox.IsVisible && _output.Text is { Length: > 0 };
        var panel = new StackPanel();
        panel.Children.Add(button);
        panel.Children.Add(_outputBox);
        Control = panel;
    }

    public ToolCallItem Item { get; }

    public Control Control { get; }

    public static string IconOf(string kind) => kind switch
    {
        "execute" => Icons.Terminal,
        "read" => Icons.File,
        "edit" or "delete" or "move" => Icons.Edit,
        "search" => Icons.Search,
        "fetch" => Icons.Globe,
        _ => Icons.Agent,
    };

    public void Update()
    {
        _icon.Content = Ui.Icon(IconOf(Item.Kind), 13);
        var what = Item.Command ?? (Item.Title.Length > 0 ? Item.Title : Item.Kind);
        var firstLine = what.Split('\n')[0].Trim();
        _title.Text = firstLine;
        ToolTip.SetTip(_title, what);
        switch (Item.Status)
        {
            case ToolCallStatus.Completed:
                StatusMarks.Set(_mark, StatusMarks.Done, "");
                break;
            case ToolCallStatus.Failed:
                StatusMarks.Set(_mark, StatusMarks.Failed, Item.ExitCode is { } code ? $" {code}" : "");
                break;
            default:
                StatusMarks.Set(_mark, null, "…");
                break;
        }

        var output = Item.Output;
        foreach (var diff in Item.Diffs)
        {
            output += (output.Length > 0 ? "\n" : "") + (diff.OldText is null ? L.T("agents.newFile", "new file:") : L.T("agents.changed", "changed:")) + diff.Path;
        }

        _output.Text = (Item.OutputTruncated ? "…\n" : "") + output.TrimEnd();
    }
}
