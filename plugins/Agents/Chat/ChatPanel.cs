using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentsPlugin.Acp;
using AgentsPlugin.Setup;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Atoll.Core.Localization;
using IconPath = Avalonia.Controls.Shapes.Path;

namespace AgentsPlugin.Chat;

/// <summary>
/// The "Агенты" panel: a one-line header (agent, state, new chat), the conversation as it streams in
/// (markdown answers, folded reasoning, the agent's steps grouped), the agent's questions, and the
/// composer — one rounded box with the text, what goes along, the session's settings and the send button.
/// </summary>
public sealed class ChatPanel : UserControl
{
    private static readonly string[] Suggestions =
    [
        L.T("agents.suggest.explain", "Explain how this project is organized"),
        L.T("agents.suggest.bugs", "Find bugs in the open file"),
        L.T("agents.suggest.tests", "Write tests for the open file"),
    ];

    private readonly IReadOnlyList<ChatController> _chats;
    private readonly Action<ChatController> _chosen;
    private ChatController _chat;
    private readonly IIdeHost _host;
    private readonly Action<ClaudeCodeStart> _openClaudeCode;
    private readonly Func<System.Threading.Tasks.Task<ChatController?>>? _addAgent;
    private readonly Action<ChatController>? _removeAgent;

    private readonly Ellipse _dot;
    private readonly TextBlock _agentName;
    private readonly Border _gate;
    private readonly ScrollViewer _gateScroll;
    private readonly ContentControl _gateIcon;
    private readonly TextBlock _gateTitle;
    private readonly TextBlock _gateText;
    private readonly Button _gateButton;
    private readonly TextBox _keyInput;
    private readonly StackPanel _empty;
    private readonly TextBlock _emptyFolder;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _items;
    private readonly TextBlock _activity;
    private readonly StackPanel _permissions;
    private readonly Border _planCard;
    private readonly TextBlock _planTitle;
    private readonly StackPanel _planList;
    private readonly Control _planChevron;
    private readonly TextBlock _status;
    private readonly Border _composer;
    private readonly WrapPanel _attachments;
    private readonly TextBox _input;
    private readonly WrapPanel _options;
    private readonly IconPath _contextRing;
    private readonly Ellipse _contextBack;
    private readonly Panel _context;
    private readonly Button _send;
    private readonly DispatcherTimer _animation;
    private readonly Button _limitsButton;
    private readonly TextBlock _limitsText;
    private readonly Border _limitsCard;
    private readonly StackPanel _limitsList;
    private readonly List<string> _files = new();

    private readonly Dictionary<TranscriptItem, ItemView> _views = new();
    private ItemView? _last;
    private Transcript? _shown;
    private bool _attachFile = true;
    private bool _attachSelection = true;
    private bool _planOpen = true;
    private int _frame;

    /// <param name="chats">One chat per agent (Codex, Claude); <paramref name="current"/> is shown.</param>
    /// <param name="chosen">The user picked another agent (to remember it).</param>
    /// <param name="openClaudeCode">Opens Claude Code in a terminal tab (the agent menu offers it).</param>
    internal ChatPanel(IReadOnlyList<ChatController> chats, ChatController current, IIdeHost host, Action<ChatController> chosen, Action<ClaudeCodeStart> openClaudeCode,
        Func<System.Threading.Tasks.Task<ChatController?>>? addAgent = null, Action<ChatController>? removeAgent = null)
    {
        _openClaudeCode = openClaudeCode;
        _addAgent = addAgent;
        _removeAgent = removeAgent;
        _chats = chats;
        _chat = current;
        _chosen = chosen;
        _host = host;

        // ---------- header ----------
        _dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        _agentName = new TextBlock { Text = current.Agent.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var agentContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        agentContent.Children.Add(_dot);
        agentContent.Children.Add(_agentName);
        var down = Ui.Icon(Icons.Chevron, 9);
        down.RenderTransform = new RotateTransform(90);
        agentContent.Children.Add(down);
        var agentButton = new Button { Classes = { "flat" }, Padding = new Thickness(6, 4), Content = agentContent };
        ToolTip.SetTip(agentButton, L.T("agents.agent", "Agent"));
        AutomationProperties.SetName(agentButton, L.T("agents.agent", "Agent"));
        agentButton.Click += (_, _) => OpenAgentMenu(agentButton);

        _limitsText = new TextBlock { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center };
        var limitsContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        limitsContent.Children.Add(Ui.Icon(Gauge, 13));
        limitsContent.Children.Add(_limitsText);
        _limitsButton = new Button { Classes = { "flat" }, Padding = new Thickness(6, 4), Content = limitsContent, IsVisible = false };
        AutomationProperties.SetName(_limitsButton, L.T("agents.limits", "Limits"));
        _limitsButton.Click += (_, _) =>
        {
            _limitsCard!.IsVisible = !_limitsCard.IsVisible;
            if (_limitsCard.IsVisible)
            {
                _ = _chat.RefreshLimitsAsync();
            }
        };

        var newChat = IconButton(Icons.Plus, L.T("agents.newChat", "New Chat"), () => _ = _chat.NewChatAsync());
        var more = IconButton(Icons.More, L.T("agents.more", "More"), () => { });
        more.Click += (_, _) => OpenMoreMenu(more);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(more, Dock.Right);
        DockPanel.SetDock(newChat, Dock.Right);
        DockPanel.SetDock(_limitsButton, Dock.Right);
        header.Children.Add(more);
        header.Children.Add(newChat);
        header.Children.Add(_limitsButton);
        header.Children.Add(new Border { Child = agentButton, HorizontalAlignment = HorizontalAlignment.Left });

        _limitsList = new StackPanel { Spacing = 10 };
        var refresh = new Button { Classes = { "flat", "small" }, Content = L.T("agents.refresh", "Refresh"), HorizontalAlignment = HorizontalAlignment.Left };
        refresh.Click += (_, _) => _ = _chat.RefreshLimitsAsync(force: true);
        var limitsContentCard = new StackPanel { Spacing = 10 };
        limitsContentCard.Children.Add(new TextBlock { Classes = { "header" }, Text = L.T("agents.limits.header", "SUBSCRIPTION ALLOWANCE LEFT") });
        limitsContentCard.Children.Add(_limitsList);
        limitsContentCard.Children.Add(refresh);
        _limitsCard = new Border { Classes = { "surface" }, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 0, 8), Child = limitsContentCard, IsVisible = false };

        // ---------- gate: install, sign in, errors ----------
        _gateIcon = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center };
        _gateTitle = new TextBlock { FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _gateText = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        _gateButton = new Button { Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        _gateButton.Click += (_, _) => OnGateButton();
        _keyInput = new TextBox { PasswordChar = '•', PlaceholderText = "sk-ant-…", IsVisible = false };
        AutomationProperties.SetName(_keyInput, L.T("agents.apiKey", "API key"));
        _keyInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OnGateButton();
                e.Handled = true;
            }
        };
        var gateContent = new StackPanel { Spacing = 10 };
        gateContent.Children.Add(_gateIcon);
        gateContent.Children.Add(_gateTitle);
        gateContent.Children.Add(_gateText);
        gateContent.Children.Add(_keyInput);
        gateContent.Children.Add(_gateButton);
        _gate = new Border { Classes = { "surface" }, Padding = new Thickness(16, 18), Margin = new Thickness(0, 8), CornerRadius = new CornerRadius(10), Child = gateContent };
        _gateScroll = new ScrollViewer { Content = _gate, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        // ---------- conversation ----------
        _emptyFolder = new TextBlock { Classes = { "caption" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _empty = new StackPanel { Spacing = 10, Margin = new Thickness(8, 40, 8, 8) };
        _empty.Children.Add(new ContentControl { Content = Ui.Icon(Icons.Agent, 34, "Ide.Accent"), HorizontalAlignment = HorizontalAlignment.Center });
        _empty.Children.Add(new TextBlock { Text = L.T("agents.empty.title", "How can I help?"), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }.WithFontSize(UiFont.Title));
        _empty.Children.Add(_emptyFolder);
        var suggestions = new StackPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var suggestion in Suggestions)
        {
            var button = new Button
            {
                Classes = { "flat" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8),
                CornerRadius = new CornerRadius(8),
                Content = new TextBlock { Text = suggestion, TextWrapping = TextWrapping.Wrap },
            };
            Ui.Bind(button, BackgroundProperty, "Ide.Surface2");
            var text = suggestion;
            button.Click += (_, _) => Send(text);
            suggestions.Children.Add(button);
        }

        _empty.Children.Add(suggestions);

        _activity = new TextBlock { Classes = { "caption" }, Margin = new Thickness(4, 2), IsVisible = false };
        _items = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 8, 8) };
        _items.Children.Add(_empty);
        _items.Children.Add(_activity);
        _scroll = new ScrollViewer { Content = _items, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        // ---------- above the composer: questions, plan, status ----------
        _permissions = new StackPanel { Spacing = 6 };

        _planChevron = Ui.Chevron();
        Ui.Turn(_planChevron, true);
        _planTitle = new TextBlock { Classes = { "header" }, VerticalAlignment = VerticalAlignment.Center };
        var planHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        planHeader.Children.Add(_planChevron);
        planHeader.Children.Add(_planTitle);
        var planButton = Ui.FoldButton(planHeader);
        _planList = new StackPanel { Spacing = 3, Margin = new Thickness(20, 0, 4, 6) };
        planButton.Click += (_, _) =>
        {
            _planOpen = !_planOpen;
            _planList.IsVisible = _planOpen;
            Ui.Turn(_planChevron, _planOpen);
        };
        var planContent = new StackPanel();
        planContent.Children.Add(planButton);
        planContent.Children.Add(_planList);
        _planCard = new Border { Classes = { "surface" }, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6), Child = planContent, IsVisible = false };

        _status = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 6) };

        // ---------- composer ----------
        _attachments = new WrapPanel { Margin = new Thickness(8, 8, 8, 0) };
        _input = new TextBox
        {
            Classes = { "composerInput" },
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 44,
            MaxHeight = 220,
            Padding = new Thickness(10, 8),
            PlaceholderText = L.T("agents.input.placeholder", "Ask {0}…", current.Agent.Name),
        };
        AutomationProperties.SetName(_input, L.T("agents.input.name", "Message to the agent"));
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        _input.GotFocus += (_, _) => Ui.Bind(_composer!, Border.BorderBrushProperty, "Ide.Accent");
        _input.LostFocus += (_, _) => Ui.Bind(_composer!, Border.BorderBrushProperty, "Ide.Border");

        _options = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        _contextBack = new Ellipse { Width = 16, Height = 16, StrokeThickness = 2 };
        Ui.Bind(_contextBack, Shape.StrokeProperty, "Ide.Border");
        _contextRing = new IconPath { Width = 16, Height = 16, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round };
        Ui.Bind(_contextRing, Shape.StrokeProperty, "Ide.TextMuted");
        _context = new Panel { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, IsVisible = false };
        _context.Children.Add(_contextBack);
        _context.Children.Add(_contextRing);

        _send = new Button
        {
            Classes = { "primary" },
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(15),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_send, L.T("agents.send", "Send"));
        _send.Click += (_, _) => SendOrStop();

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_context);
        right.Children.Add(_send);
        var attach = IconButton(Icons.Plus, L.T("agents.attach", "Add Files"), () => { });
        attach.Click += (_, _) => OpenAttachMenu(attach);
        var toolbar = new DockPanel { Margin = new Thickness(6, 0, 6, 6) };
        DockPanel.SetDock(right, Dock.Right);
        DockPanel.SetDock(attach, Dock.Left);
        toolbar.Children.Add(right);
        toolbar.Children.Add(attach);
        toolbar.Children.Add(_options);

        var composerContent = new StackPanel();
        composerContent.Children.Add(_attachments);
        composerContent.Children.Add(_input);
        composerContent.Children.Add(toolbar);
        _composer = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = composerContent };
        Ui.Bind(_composer, Border.BackgroundProperty, "Ide.Surface2");
        Ui.Bind(_composer, Border.BorderBrushProperty, "Ide.Border");

        // Files dragged from Explorer or the file tree onto the panel go along with the message.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFilesDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ShowDropTarget(false));
        AddHandler(DragDrop.DropEvent, OnFilesDrop);

        var bottom = new StackPanel();
        bottom.Children.Add(_permissions);
        bottom.Children.Add(_planCard);
        bottom.Children.Add(_status);
        bottom.Children.Add(_composer);

        var root = new DockPanel { Margin = new Thickness(6, 2, 6, 6) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_limitsCard, Dock.Top);
        DockPanel.SetDock(_gateScroll, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(_limitsCard);
        root.Children.Add(bottom); // before the card: in a low window the card scrolls, the field stays whole
        root.Children.Add(_gateScroll);
        root.Children.Add(_scroll);
        Content = root;

        // Fluent paints a focused text box dark with its own border: here the composer is the frame.
        foreach (var state in new Func<Avalonia.Styling.Selector?, Avalonia.Styling.Selector>[]
                 {
                     s => s.OfType<TextBox>().Class("composerInput"),
                     s => s.OfType<TextBox>().Class("composerInput").Class(":focus"),
                     s => s.OfType<TextBox>().Class("composerInput").Class(":pointerover"),
                 })
        {
            Styles.Add(new Avalonia.Styling.Style(s => state(s).Template().OfType<Border>().Name("PART_BorderElement"))
            {
                Setters =
                {
                    new Avalonia.Styling.Setter(Border.BackgroundProperty, Brushes.Transparent),
                    new Avalonia.Styling.Setter(Border.BorderThicknessProperty, new Thickness(0)),
                },
            });
        }

        _animation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _animation.Tick += (_, _) => Animate();

        Listen(_chat);
        _host.ThemeChanged += OnThemeChanged;
        Update();
    }

    /// <summary>The chat shown now.</summary>
    internal ChatController Current => _chat;

    private void Listen(ChatController chat)
    {
        chat.Changed += Update;
        chat.TranscriptReplaced += ShowTranscript;
        chat.PermissionAsked += ShowPermission;
    }

    private void Unlisten(ChatController chat)
    {
        chat.Changed -= Update;
        chat.TranscriptReplaced -= ShowTranscript;
        chat.PermissionAsked -= ShowPermission;
    }

    /// <summary>Shows another agent's chat (each keeps its own conversation and process).</summary>
    internal void SwitchTo(ChatController chat)
    {
        if (chat == _chat)
        {
            return;
        }

        Unlisten(_chat);
        _chat = chat;
        Listen(chat);
        _limitsCard.IsVisible = false;
        _keyInput.Text = null;
        _chosen(chat);
        ShowTranscript();
        _ = chat.RefreshAsync();
    }

    /// <summary>The panel was opened: check the agent and the active file.</summary>
    public void OnShown()
    {
        _ = _chat.RefreshAsync();
        UpdateAttachments();
    }

    /// <summary>The plugin is switched off: stop listening to the IDE.</summary>
    public void Detach()
    {
        _host.ThemeChanged -= OnThemeChanged;
        _animation.Stop();
    }

    /// <summary>The active file or its selection changed: the chips of what goes along.</summary>
    public void UpdateAttachments()
    {
        _attachments.Children.Clear();
        var active = _host.Editor.Active;
        if (active is not null)
        {
            _attachments.Children.Add(Chip(Icons.File, System.IO.Path.GetFileName(active.FilePath), _attachFile,
                L.T("agents.attach.file.tip", "The open file (with unsaved edits) goes with the message"),
                () => _attachFile = !_attachFile));
            if (active.Selection.Length > 0)
            {
                var (start, _) = active.GetPosition(active.Selection.Start);
                var (end, _) = active.GetPosition(active.Selection.Start + active.Selection.Length);
                _attachments.Children.Add(Chip(Icons.Edit, start == end ? L.T("agents.attach.line", "line {0}", start + 1) : L.T("agents.attach.lines", "lines {0}–{1}", start + 1, end + 1), _attachSelection,
                    L.T("agents.attach.selection.tip", "The selected text goes with the message"), () => _attachSelection = !_attachSelection));
            }
        }

        foreach (var file in _files)
        {
            var path = file;
            _attachments.Children.Add(Chip(ChatController.ImageType(path) is null ? Icons.File : Icons.Globe, System.IO.Path.GetFileName(path), true,
                path, () => _files.Remove(path), removeOnly: true));
        }

        _attachments.IsVisible = _attachments.Children.Count > 0;
    }

    private void OnFilesDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true; // not the window's "open the dropped files"
        ShowDropTarget(true);
    }

    private void OnFilesDrop(object? sender, DragEventArgs e)
    {
        ShowDropTarget(false);
        var dropped = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(item => item.TryGetLocalPath())
            .OfType<string>()
            .ToList();
        if (dropped.Count == 0)
        {
            return;
        }

        e.Handled = true;
        var added = AddFiles(dropped);
        if (added < dropped.Count)
        {
            // Folders and files already in the list are left out; say so instead of doing nothing silently.
            _host.SetStatus(L.T("agents.drop.skipped", "Only files go along with the message: folders and files already added are left out"));
        }

        _input.Focus();
    }

    /// <summary>The composer's frame in the accent color while files are dragged over the panel.</summary>
    private void ShowDropTarget(bool on) =>
        Ui.Bind(_composer!, Border.BorderBrushProperty, on || _input.IsFocused ? "Ide.Accent" : "Ide.Border");

    /// <summary>Adds the files (not folders, not twice) to what goes along; returns how many were added.</summary>
    private int AddFiles(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths)
        {
            if (File.Exists(path) && !_files.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _files.Add(path);
                added++;
            }
        }

        UpdateAttachments();
        return added;
    }

    /// <summary>"+": a file from the disk, or one of the files open in tabs.</summary>
    private void OpenAttachMenu(Control anchor)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        var pick = new MenuItem { Header = L.T("agents.attach.fromDisk", "File from Disk…") };
        pick.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top)
            {
                return;
            }

            var picked = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = L.T("agents.attach.pick.title", "Add to the Message"),
                AllowMultiple = true,
            });
            AddFiles(picked.Select(file => file.TryGetLocalPath()).OfType<string>());
            _input.Focus();
        };
        menu.Items.Add(pick);

        var active = _host.Editor.Active?.FilePath;
        var open = _host.Editor.OpenDocuments.Select(d => d.FilePath)
            .Where(p => !string.Equals(p, active, StringComparison.OrdinalIgnoreCase) && !_files.Contains(p, StringComparer.OrdinalIgnoreCase))
            .Take(12).ToList();
        if (open.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var path in open)
            {
                var item = new MenuItem { Header = System.IO.Path.GetFileName(path) };
                ToolTip.SetTip(item, path);
                item.Click += (_, _) =>
                {
                    _files.Add(path);
                    UpdateAttachments();
                };
                menu.Items.Add(item);
            }
        }

        menu.ShowAt(anchor);
    }

    /// <summary>What goes along: a small rounded chip; pressing it leaves it out (dimmed) or puts it back.</summary>
    private Button Chip(string icon, string text, bool on, string tip, Action toggle, bool removeOnly = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(Ui.Icon(icon, 12));
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextDecorations = on ? null : TextDecorations.Strikethrough }.WithFontSize(UiFont.Medium));
        content.Children.Add(Icons.View(on ? Icons.Close : Icons.Plus, 10));
        var chip = new Button
        {
            Classes = { "flat" },
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(6),
            Content = content,
            Opacity = on ? 1 : 0.55,
        };
        Ui.Bind(chip, BackgroundProperty, "Ide.IslandBg");
        ToolTip.SetTip(chip, tip + (removeOnly ? L.T("agents.chip.remove", " — click to remove") : on ? L.T("agents.chip.off", " — click to stop sending") : L.T("agents.chip.on", " — click to send")));
        AutomationProperties.SetName(chip, text);
        chip.Click += (_, _) =>
        {
            toggle();
            UpdateAttachments();
        };
        return chip;
    }

    // ---------- state ----------

    private void Update()
    {
        var state = _chat.State;
        _agentName.Text = _chat.Agent.Name;
        Ui.Bind(_dot, Shape.FillProperty, state switch
        {
            ChatState.Error => "Ide.Error",
            ChatState.Ready => "Ide.Accent",
            _ => "Ide.TextMuted",
        });
        _dot.Opacity = state == ChatState.Ready && !_chat.IsTurnRunning ? 0.6 : 1;
        ToolTip.SetTip(_dot, state switch
        {
            ChatState.Ready => _chat.IsTurnRunning ? L.T("agents.state.working", "working") : L.T("agents.state.ready", "ready"),
            ChatState.Error => L.T("agents.state.error", "error"),
            ChatState.NeedsSignIn => L.T("agents.state.signIn", "sign-in needed"),
            ChatState.NeedsApiKey => L.T("agents.state.apiKey", "API key needed"),
            ChatState.NeedsSetup => L.T("agents.state.notInstalled", "not installed"),
            _ => L.T("agents.state.starting", "starting"),
        });

        var gate = Gate(state);
        _gate.IsVisible = _gateScroll.IsVisible = gate.Title is not null;
        _gateIcon.Content = gate.Title is null ? null : Ui.Icon(Icons.Agent, 28, state == ChatState.Error ? "Ide.Error" : "Ide.Accent");
        _gateTitle.Text = gate.Title;
        _gateText.Text = gate.Text;
        _gateText.IsVisible = gate.Text is { Length: > 0 };
        _gateButton.IsVisible = gate.Button is not null;
        _gateButton.Content = gate.Button;
        _keyInput.IsVisible = state == ChatState.NeedsApiKey;

        var ready = state == ChatState.Ready;
        _scroll.IsVisible = ready || _chat.Transcript is not null;
        // While something has to be installed or signed in to first, there is nobody to write to: no field that looks broken.
        _composer.IsVisible = ready || state is ChatState.Starting || _chat.Transcript is not null;
        _composer.IsEnabled = ready;
        _composer.Opacity = ready ? 1 : 0.7;
        var running = _chat.IsTurnRunning;
        _send.Content = Ui.Icon(running ? Icons.Stop : Icons.Send, running ? 11 : 15, "Ide.WindowBg");
        ToolTip.SetTip(_send, running ? L.T("agents.stop.tip", "Stop (Esc)") : L.T("agents.send.tip", "Send (Enter)"));
        AutomationProperties.SetName(_send, running ? L.T("agents.stop", "Stop") : L.T("agents.send", "Send"));
        _status.Text = ready ? _chat.Message : null;
        _status.IsVisible = _status.Text is { Length: > 0 };
        _emptyFolder.Text = _host.RootFolder is { } folder
            ? L.T("agents.empty.hint", "{0} works in the folder “{1}”: reads files, runs commands and edits code.", _chat.Agent.Name, System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder)))
            : null;
        _empty.IsVisible = ready && _chat.Transcript is { Items.Count: 0 };
        _input.PlaceholderText = L.T("agents.input.placeholder", "Ask {0}…", _agentName.Text);

        if (running && !_animation.IsEnabled)
        {
            _animation.Start();
        }
        else if (!running && _animation.IsEnabled)
        {
            _animation.Stop();
            Animate();
        }

        _activity.IsVisible = running;
        UpdateLimits();
        UpdateOptions();
        UpdateAttachments();
    }

    /// <summary>A gauge: what is left of the plan.</summary>
    private const string Gauge = "M 4 16 A 8 8 0 1 1 20 16 M 12 16 L 15.5 10.5";

    /// <summary>The header shows what runs out first; the card shows each window with a bar and when it resets.</summary>
    private void UpdateLimits()
    {
        var limits = _chat.Limits;
        _limitsButton.IsVisible = limits is not null;
        if (limits is null)
        {
            _limitsCard.IsVisible = false;
            return;
        }

        var least = limits.LeastLeft;
        _limitsText.Text = least is { } l ? $"{l}%" : limits.Credits ?? "";
        _limitsText.ClearValue(TextBlock.ForegroundProperty);
        if (least is < 15)
        {
            Ui.Bind(_limitsText, TextBlock.ForegroundProperty, "Ide.Error");
        }

        ToolTip.SetTip(_limitsButton, string.Join("\n", limits.Windows.Select(w => w.Resets is { } r ? L.T("agents.limits.leftReset", "{0}: {1}% left, reset {2}", w.Label, w.PercentLeft, r) : L.T("agents.limits.left", "{0}: {1}% left", w.Label, w.PercentLeft)))
                                      + (limits.Credits is { } c ? L.T("agents.limits.credits", "\nCredits: {0}", c) : ""));

        _limitsList.Children.Clear();
        foreach (var window in limits.Windows)
        {
            var row = new StackPanel { Spacing = 4 };
            var line = new DockPanel();
            var left = new TextBlock { Text = $"{window.PercentLeft}%", FontWeight = FontWeight.SemiBold };
            DockPanel.SetDock(left, Dock.Right);
            line.Children.Add(left);
            line.Children.Add(new TextBlock { Text = window.Label });
            row.Children.Add(line);
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = window.PercentLeft, Height = 5, MinHeight = 5, CornerRadius = new CornerRadius(3) };
            if (window.PercentLeft < 15)
            {
                Ui.Bind(bar, ProgressBar.ForegroundProperty, "Ide.Error");
            }

            row.Children.Add(bar);
            if (window.Resets is { } resets)
            {
                row.Children.Add(new TextBlock { Classes = { "caption" }, Text = L.T("agents.limits.reset", "reset") + resets });
            }

            _limitsList.Children.Add(row);
        }

        if (limits.Credits is { } credits)
        {
            _limitsList.Children.Add(new TextBlock { Classes = { "caption" }, Text = L.T("agents.limits.creditsLine", "Credits: {0}", credits), TextWrapping = TextWrapping.Wrap });
        }

        if (_chat.LimitsAt != default)
        {
            _limitsList.Children.Add(new TextBlock { Classes = { "caption" }, Text = L.T("agents.limits.asOf", "{0} data as of {1:HH:mm}", _chat.Agent.Name, _chat.LimitsAt.ToLocalTime()) });
        }
    }

    private (string? Title, string? Text, string? Button) Gate(ChatState state)
    {
        var name = _chat.Agent.Name;
        return state switch
        {
            ChatState.NoFolder => (L.T("agents.noFolder.title", "Open a project folder"), L.T("agents.noFolder.text", "{0} works in a folder: reads its files, runs commands, edits code.", name), null),
            ChatState.Untrusted => (L.T("agents.untrusted.title", "Restricted Mode"),
                L.T("agents.untrusted.text", "{0} runs commands in the project folder, and you do not trust this folder yet: it could slip it its own instructions and programs. Trust only your own folders and ones you know.", name),
                L.T("agents.untrusted.trust", "Trust This Folder")),
            ChatState.NeedsSetup => _chat.SetupState is { IsReady: false } setup
                ? (setup.Title ?? L.T("agents.install.title", "Install {0}", name), setup.Text, setup.Button)
                : (L.T("agents.install.title", "Install {0}", name), L.T("agents.install.checking", "Checking what is installed…"), null),
            ChatState.Installing => (L.T("agents.installing", "Installing…"), _chat.Message, null),
            ChatState.Starting => (L.T("agents.starting", "Starting {0}…", name), null, null),
            ChatState.SigningIn => (L.T("agents.signingIn", "Signing In"), _chat.Message, null),
            ChatState.NeedsSignIn => (L.T("agents.signIn.title", "Sign in to {0}", name),
                L.T("agents.signIn.text", "With your ChatGPT subscription: sign-in opens in the browser, the IDE does not see the password.") + (_chat.Message is { } m ? "\n\n" + m : ""),
                L.T("agents.signIn.button", "Sign In with {0}", _chat.SignInName)),
            ChatState.NeedsApiKey => (L.T("agents.apiKey.title", "Anthropic API Key"),
                L.T("agents.apiKey.text.1", "The chat with Claude works with your API key (Claude Console → API keys), billed at API rates.")
                + L.T("agents.apiKey.text.2", "The key is kept in Windows Credential Manager and given only to Claude on this computer.")
                + L.T("agents.apiKey.text.3", "A Claude Pro/Max subscription cannot be used here — for it there is Claude Code in a terminal tab (the agent menu).")
                + (_chat.Message is { } k ? "\n\n" + k : ""),
                L.T("agents.apiKey.save", "Save the Key")),
            ChatState.Error => (L.T("agents.error.title", "Something Went Wrong"), _chat.Message, L.T("agents.error.retry", "Retry")),
            _ => (null, null, null),
        };
    }

    private void OnGateButton()
    {
        switch (_chat.State)
        {
            case ChatState.NeedsSetup:
                _ = _chat.InstallAsync();
                break;
            case ChatState.Untrusted:
                _chat.TrustFolder();
                break;
            case ChatState.NeedsSignIn:
                _ = _chat.SignInAsync();
                break;
            case ChatState.NeedsApiKey:
                if (_keyInput.Text is { Length: > 0 } key)
                {
                    _keyInput.Text = null;
                    _ = _chat.SaveApiKeyAsync(key);
                }

                break;
            case ChatState.Error:
                _ = _chat.NewChatAsync();
                break;
        }
    }

    private void OpenAgentMenu(Control anchor)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var chat in _chats)
        {
            var item = new MenuItem
            {
                Header = $"{chat.Agent.Name} — {chat.Agent.Description}",
                Icon = chat == _chat ? Icons.View(Icons.Check, 14) : null,
            };
            AutomationProperties.SetName(item, chat.Agent.Name + " — " + chat.Agent.Description);
            var target = chat;
            item.Click += (_, _) => SwitchTo(target);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        // Claude Code with the subscription: the official program in a terminal tab, its own conversations.
        var claude = new MenuItem { Header = L.T("agents.menu.claudeCode", "Claude Code — in a terminal tab") };
        ToolTip.SetTip(claude, L.T("agents.menu.claudeCode.tip", "The official Claude Code with your Claude subscription: it signs in by itself, in the browser"));
        foreach (var (start, text) in new[]
                 {
                     (ClaudeCodeStart.New, L.T("agents.menu.claudeCode.new", "New Conversation")),
                     (ClaudeCodeStart.Continue, L.T("agents.menu.claudeCode.continue", "Continue the Last Conversation")),
                     (ClaudeCodeStart.Choose, L.T("agents.menu.claudeCode.choose", "Choose a Conversation…")),
                 })
        {
            var item = new MenuItem { Header = text };
            var how = start;
            item.Click += (_, _) => _openClaudeCode(how);
            claude.Items.Add(item);
        }

        menu.Items.Add(claude);

        if (_addAgent is { } add)
        {
            menu.Items.Add(new Separator());
            var other = new MenuItem { Header = L.T("agents.menu.other", "Other Agents (ACP Registry)…") };
            ToolTip.SetTip(other, L.T("agents.menu.other.tip", "Gemini CLI, GitHub Copilot, Grok, Qwen Code, OpenCode, goose and others from the Agent Client Protocol registry"));
            other.Click += async (_, _) =>
            {
                if (await add() is { } chat)
                {
                    SwitchTo(chat);
                }
            };
            menu.Items.Add(other);
        }

        menu.ShowAt(anchor);
    }

    private void OpenMoreMenu(Control anchor)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var stop = new MenuItem { Header = L.T("agents.menu.stop", "Stop {0}", _chat.Agent.Name), IsEnabled = !_chat.IsTurnRunning };
        stop.Click += (_, _) => _chat.StopAgent();
        menu.Items.Add(stop);
        if (_chat.Agent is Setup.IApiKeyAgent { HasApiKey: true })
        {
            var change = new MenuItem { Header = L.T("agents.menu.changeKey", "Change the API Key…") };
            change.Click += (_, _) => _chat.ForgetApiKey();
            menu.Items.Add(change);
        }

        menu.Items.Add(new Separator());
        var history = new MenuItem { Header = L.T("agents.history.menu", "Past Conversations…"), IsEnabled = _chat.CanOpenHistory != false && !_chat.IsTurnRunning };
        ToolTip.SetTip(history, _chat.CanOpenHistory == false
            ? L.T("agents.history.unsupported", "{0} cannot open past conversations", _chat.Agent.Name)
            : L.T("agents.history.tip", "Conversations in this folder: open one to go on with it"));
        history.Click += (_, _) => _ = ShowHistoryAsync(anchor);
        menu.Items.Add(history);

        if (_chat.Mcp is { } mcp)
        {
            menu.Items.Add(McpMenu(mcp));
        }

        if (_chat.Agent is Registry.RegistryAgentSetup added && _removeAgent is { } remove)
        {
            menu.Items.Add(new Separator());
            var item = new MenuItem { Header = L.T("agents.menu.remove", "Remove {0} from the Agents", added.Name), IsEnabled = !_chat.IsTurnRunning };
            item.Click += (_, _) =>
            {
                var gone = _chat;
                SwitchTo(_chats[0]);
                remove(gone);
            };
            menu.Items.Add(item);
        }

        menu.ShowAt(anchor);
    }

    // ---------- past conversations ----------

    /// <summary>The list of past conversations (the agent is asked, so it may start first); each opens or is deleted.</summary>
    private async System.Threading.Tasks.Task ShowHistoryAsync(Control anchor)
    {
        IReadOnlyList<SessionSummary> sessions;
        try
        {
            _host.SetStatus(L.T("agents.history.loading", "Looking for past conversations…"));
            sessions = await _chat.ListHistoryAsync();
            _host.SetStatus("");
        }
        catch (Exception ex) when (ex is Atoll.Core.Rpc.RpcException or InvalidOperationException or IOException)
        {
            _host.SetStatus(L.T("agents.history.failed", "Past conversations are not available:") + " " + ex.Message);
            return;
        }

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        if (_chat.CanOpenHistory == false)
        {
            menu.Items.Add(new MenuItem { Header = L.T("agents.history.unsupported", "{0} cannot open past conversations", _chat.Agent.Name), IsEnabled = false });
        }
        else if (sessions.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = L.T("agents.history.empty", "No past conversations in this folder"), IsEnabled = false });
        }

        foreach (var session in sessions.Take(30))
        {
            var title = session.Title is { Length: > 0 } t ? ReadableTitle(t) : L.T("agents.history.untitled", "Untitled conversation");
            var when = session.UpdatedAt is { } at ? at.ToLocalTime().ToString("g", L.Culture) : "";
            var entry = new MenuItem { Header = when.Length > 0 ? $"{title} · {when}" : title };
            var target = session;
            var open = new MenuItem { Header = L.T("agents.history.open", "Open") };
            open.Click += (_, _) => _ = _chat.OpenFromHistoryAsync(target);
            entry.Items.Add(open);
            var delete = new MenuItem { Header = L.T("agents.history.delete", "Delete…") };
            delete.Click += (_, _) => _ = DeleteHistoryAsync(target, title);
            entry.Items.Add(delete);
            menu.Items.Add(entry);
        }

        menu.ShowAt(anchor);
    }

    /// <summary>A title as the agent made it from the first message, without Markdown links ("[@file](file:///…)" → "@file").</summary>
    internal static string ReadableTitle(string title)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(title, @"\[([^\]]*)\]\([^)]*\)", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length <= 70 ? text : text[..67].TrimEnd() + "…";
    }

    private async System.Threading.Tasks.Task DeleteHistoryAsync(SessionSummary session, string title)
    {
        var answer = await new ConfirmDialog(L.T("agents.history.deleteTitle", "Delete the Conversation?"),
                L.T("agents.history.deleteText", "“{0}” will be deleted from {1} and cannot be opened again.", title, _chat.Agent.Name),
                saveText: L.T("agents.history.deleteButton", "Delete"), discardText: null)
            .ShowDialog<ConfirmResult>(_host.Window);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        try
        {
            await _chat.DeleteFromHistoryAsync(session);
            _host.SetStatus(L.T("agents.history.deleted", "Conversation deleted"));
        }
        catch (Exception ex) when (ex is Atoll.Core.Rpc.RpcException or InvalidOperationException or IOException)
        {
            _host.SetStatus(L.T("agents.history.deleteFailed", "The conversation was not deleted:") + " " + ex.Message);
        }
    }

    // ---------- MCP servers ----------

    /// <summary>
    /// "MCP Servers ▸": each server with what happens to it at the next chat start; a project's server waiting for
    /// approval is approved from here, the user's own list is opened from here.
    /// </summary>
    private MenuItem McpMenu(Mcp.McpSource mcp)
    {
        var entries = mcp.Entries(_host.RootFolder, _chat.AgentInfo);
        var sent = entries.Count(e => e.State == Mcp.McpState.Sent);
        var root = new MenuItem { Header = L.T("agents.mcp.menu", "MCP Servers ({0} of {1})", sent, entries.Count) };
        foreach (var entry in entries)
        {
            var (icon, tip) = entry.State switch
            {
                Mcp.McpState.Sent => (Icons.Check, L.T("agents.mcp.sent", "Given to the agent")),
                Mcp.McpState.NeedsApproval => (Icons.Circle, L.T("agents.mcp.approveTip", "From the project — click to see exactly what runs and approve it")),
                _ => (Icons.Warning, entry.Reason ?? ""),
            };
            var where = entry.Server.Origin == Mcp.McpOrigin.User ? L.T("agents.mcp.mine", "mine") : System.IO.Path.GetFileName(entry.Server.SourceFile);
            var item = new MenuItem { Header = $"{entry.Server.Name} · {where}", Icon = Icons.View(icon, 14) };
            ToolTip.SetTip(item, entry.Reason is { } reason && entry.State != Mcp.McpState.Sent ? reason : tip);
            var server = entry.Server;
            if (entry.State == Mcp.McpState.NeedsApproval)
            {
                item.Click += (_, _) => _ = ApproveMcpAsync(mcp, server);
            }
            else if (entry.State == Mcp.McpState.Sent && server.Origin == Mcp.McpOrigin.Project)
            {
                item.Click += (_, _) => _ = RevokeMcpAsync(mcp, server);
            }

            root.Items.Add(item);
        }

        if (entries.Count == 0)
        {
            root.Items.Add(new MenuItem { Header = L.T("agents.mcp.none", "None yet: add them to your mcp.json or the project's .mcp.json"), IsEnabled = false });
        }

        root.Items.Add(new Separator());
        var edit = new MenuItem { Header = L.T("agents.mcp.edit", "Edit My MCP Servers (mcp.json)") };
        edit.Click += (_, _) => _ = _host.OpenFileAsync(mcp.EnsureUserFile());
        root.Items.Add(edit);
        root.Items.Add(new MenuItem { Header = L.T("agents.mcp.nextChat", "Changes apply to the next chat"), IsEnabled = false });
        return root;
    }

    /// <summary>What exactly runs (or is called) and with which variables — the values of the variables are not shown.</summary>
    private static string McpDetails(Mcp.McpServer server)
    {
        var lines = new List<string> { L.T("agents.mcp.from", "From: {0}", server.SourceFile) };
        if (server.Transport == Mcp.McpTransport.Stdio)
        {
            lines.Add(L.T("agents.mcp.runs", "Runs: {0}", server.Command ?? ""));
            if (server.Arguments.Count > 0)
            {
                lines.Add(L.T("agents.mcp.args", "Arguments: {0}", string.Join(" ", server.Arguments)));
            }

            if (server.Variables.Count > 0)
            {
                lines.Add(L.T("agents.mcp.env", "Environment variables: {0}", string.Join(", ", server.Variables.Select(v => v.Name))));
            }
        }
        else
        {
            lines.Add(L.T("agents.mcp.calls", "Calls: {0}", server.Url ?? ""));
            if (server.HeaderList.Count > 0)
            {
                lines.Add(L.T("agents.mcp.headers", "Headers: {0}", string.Join(", ", server.HeaderList.Select(h => h.Name))));
            }
        }

        return string.Join("\n", lines);
    }

    private async System.Threading.Tasks.Task ApproveMcpAsync(Mcp.McpSource mcp, Mcp.McpServer server)
    {
        var answer = await new ConfirmDialog(L.T("agents.mcp.approveTitle", "Give the Agent “{0}”?", server.Name),
                L.T("agents.mcp.approveText", "This MCP server comes from the project, not from you. The agent can use it in the next chats; a stdio server is a program that runs on this computer.") +
                "\n\n" + McpDetails(server) + "\n\n" +
                L.T("agents.mcp.approveNote", "If the project's file changes this server, it waits for approval again."),
                saveText: L.T("agents.mcp.approve", "Approve"), discardText: null)
            .ShowDialog<ConfirmResult>(_host.Window);
        if (answer == ConfirmResult.Save)
        {
            mcp.Approvals.Approve(server);
            _host.SetStatus(L.T("agents.mcp.approved", "“{0}” approved: the agent gets it in the next chat", server.Name));
        }
    }

    private async System.Threading.Tasks.Task RevokeMcpAsync(Mcp.McpSource mcp, Mcp.McpServer server)
    {
        var answer = await new ConfirmDialog(L.T("agents.mcp.revokeTitle", "Stop Giving “{0}”?", server.Name),
                McpDetails(server),
                saveText: L.T("agents.mcp.revoke", "Stop Giving"), discardText: null)
            .ShowDialog<ConfirmResult>(_host.Window);
        if (answer == ConfirmResult.Save)
        {
            mcp.Approvals.Revoke(server);
            _host.SetStatus(L.T("agents.mcp.revoked", "“{0}”: the approval is taken back; the next chat goes without it", server.Name));
        }
    }

    private void Animate()
    {
        _frame++;
        var dots = new string('.', _frame % 3 + 1);
        _activity.Text = (_last is ToolGroupView ? L.T("agents.activity.working", "Working") : L.T("agents.activity.thinking", "Thinking")) + dots;
        foreach (var view in _views.Values.Distinct())
        {
            view.Tick(_frame);
        }
    }

    // ---------- settings of the session ----------

    /// <summary>Model, reasoning effort and mode as small muted buttons with a menu; the ring shows the context used.</summary>
    private void UpdateOptions()
    {
        _options.Children.Clear();
        var transcript = _chat.Transcript;
        if (transcript is not null)
        {
            // Model and reasoning effort share one button ("6.1 Terra · Medium"), the mode has its own: one row fits.
            var model = transcript.ConfigOptions.FirstOrDefault(o => o.Category == "model");
            var effort = transcript.ConfigOptions.FirstOrDefault(o => o.Category == "thought_level");
            var mode = transcript.ConfigOptions.FirstOrDefault(o => o.Category == "mode");
            var brain = new[] { model, effort }.OfType<ConfigOption>().ToList();
            if (brain.Count > 0)
            {
                _options.Children.Add(OptionButton(string.Join(" · ", brain.Select(CurrentName)), L.T("agents.options.brain.tip", "Model and reasoning depth"), brain));
            }

            if (mode is not null)
            {
                var short_ = mode.CurrentValue switch
                {
                    "read-only" => L.T("agents.mode.readOnly", "Read Only"),
                    "workspace-write" => L.T("agents.mode.folder", "Folder"),
                    "agent" => L.T("agents.mode.auto", "Auto"),
                    "agent-full-access" => L.T("agents.mode.full", "Full Access"),
                    _ => CurrentName(mode),
                };
                _options.Children.Add(OptionButton(short_, L.T("agents.mode.tip", "Mode: {0} — what the agent asks permission for", CurrentName(mode)), [mode]));
            }
        }

        if (transcript?.Usage is { Size: > 0 } usage)
        {
            var share = Math.Clamp((double)usage.Used / usage.Size, 0, 0.9999);
            _contextRing.Data = Arc(share, 7);
            ToolTip.SetTip(_context, L.T("agents.context.tip", "Context used: {0:P0}: {1:N0} of {2:N0} tokens", share, usage.Used, usage.Size));
            _context.IsVisible = true;
        }
        else
        {
            _context.IsVisible = false;
        }
    }

    /// <summary>A circle arc from the top, clockwise, for a share of the whole (in a 16×16 box).</summary>
    private static Geometry Arc(double share, double radius)
    {
        const double center = 8;
        var angle = share * 2 * Math.PI;
        var x = center + radius * Math.Sin(angle);
        var y = center - radius * Math.Cos(angle);
        var large = share > 0.5 ? 1 : 0;
        return Geometry.Parse(FormattableString.Invariant($"M {center} {center - radius} A {radius} {radius} 0 {large} 1 {x:0.##} {y:0.##}"));
    }

    /// <summary>A mode in which the agent runs anything anywhere without asking (Codex: "agent-full-access").</summary>
    internal static bool IsFullAccess(string modeValue) =>
        modeValue.Contains("full-access", StringComparison.OrdinalIgnoreCase) || modeValue.Contains("full_access", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Full access asks first (docs/SECURITY.md, S10): in it the agent reads and changes any file and runs any
    /// command on the computer without asking — saved passwords and keys included.
    /// </summary>
    private async System.Threading.Tasks.Task ConfirmFullAccessAsync(string optionId, string value)
    {
        var answer = await _host.ShowBannerAsync("agents-full-access",
            L.T("agents.full.warning.1", "Full access: {0} will be able to read and change any files of the computer and run any commands without asking —", _agentName.Text)
            + L.T("agents.full.warning.2", "including getting to saved passwords and keys. Turn it on only for a while and only for projects you trust."),
            [L.T("agents.full.enable", "Enable Full Access"), L.T("agents.full.cancel", "Cancel")]);
        if (answer == 0)
        {
            await _chat.SetOptionAsync(optionId, value);
        }
    }

    private static string CurrentName(ConfigOption option) =>
        option.Choices.FirstOrDefault(c => c.Value == option.CurrentValue)?.Name ?? option.CurrentValue;

    private Button OptionButton(string text, string tip, IReadOnlyList<ConfigOption> options)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(new TextBlock { Text = text, Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 });
        var chevron = Ui.Icon(Icons.Chevron, 7);
        chevron.RenderTransform = new RotateTransform(90);
        content.Children.Add(chevron);
        var button = new Button { Classes = { "flat" }, Padding = new Thickness(6, 3), Content = content };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => OpenOptionMenu(button, options);
        return button;
    }

    /// <summary>The values of one or more settings, each under its own heading when there are several.</summary>
    private void OpenOptionMenu(Control anchor, IReadOnlyList<ConfigOption> options)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var option in options)
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            if (options.Count > 1)
            {
                menu.Items.Add(new MenuItem { Header = option.Category == "thought_level" ? L.T("agents.option.depth", "Reasoning Depth") : option.Category == "model" ? L.T("agents.option.model", "Model") : option.Name, IsEnabled = false });
            }

            foreach (var choice in option.Choices)
            {
                var item = new MenuItem { Header = choice.Name, Icon = choice.Value == option.CurrentValue ? Icons.View(Icons.Check, 14) : null };
                if (choice.Description is { Length: > 0 } description)
                {
                    ToolTip.SetTip(item, description);
                }

                var id = option.Id;
                var value = choice.Value;
                var risky = option.Category == "mode" && IsFullAccess(value);
                item.Click += (_, _) => _ = risky ? ConfirmFullAccessAsync(id, value) : _chat.SetOptionAsync(id, value);
                menu.Items.Add(item);
            }
        }

        menu.ShowAt(anchor);
    }

    // ---------- the conversation ----------

    private void ShowTranscript()
    {
        if (_shown is { } old)
        {
            old.ItemAdded -= OnItemAdded;
            old.ItemChanged -= OnItemChanged;
            old.StateChanged -= OnTranscriptState;
        }

        _items.Children.Clear();
        _items.Children.Add(_empty);
        _items.Children.Add(_activity);
        _views.Clear();
        _last = null;
        _permissions.Children.Clear();
        _shown = _chat.Transcript;
        if (_shown is { } transcript)
        {
            foreach (var item in transcript.Items)
            {
                OnItemAdded(item);
            }

            transcript.ItemAdded += OnItemAdded;
            transcript.ItemChanged += OnItemChanged;
            transcript.StateChanged += OnTranscriptState;
        }

        OnTranscriptState();
        Update();
    }

    private void OnItemAdded(TranscriptItem item)
    {
        _empty.IsVisible = false;
        var atEnd = IsScrolledToEnd();

        // Steps one after another make one group.
        if (item is ToolCallItem call && _last is ToolGroupView group)
        {
            group.Add(call);
            _views[item] = group;
        }
        else
        {
            ItemView view = item switch
            {
                TextItem { Role: MessageRole.User } user => new UserMessageView(user),
                TextItem { Role: MessageRole.Thought } thought => new ThoughtView(thought),
                TextItem text => new AgentMessageView(text, this, OpenLink),
                ToolCallItem first => NewGroup(first),
                Review.TurnChanges changes => new ChangesView(changes, _chat, _host),
                _ => throw new ArgumentOutOfRangeException(nameof(item)),
            };
            _views[item] = view;
            _last = view;
            _items.Children.Insert(_items.Children.Count - 1, view.Control); // before the activity line
        }

        if (atEnd || item is TextItem { Role: MessageRole.User })
        {
            ScrollToEndLater();
        }
    }

    private static ToolGroupView NewGroup(ToolCallItem first)
    {
        var group = new ToolGroupView();
        group.Add(first);
        return group;
    }

    private void OnItemChanged(TranscriptItem item)
    {
        var atEnd = IsScrolledToEnd();
        if (_views.TryGetValue(item, out var view))
        {
            view.Update();
        }

        if (atEnd)
        {
            ScrollToEndLater();
        }
    }

    private void OnTranscriptState()
    {
        _planList.Children.Clear();
        var plan = _shown?.Plan ?? [];
        foreach (var entry in plan)
        {
            var row = new DockPanel();
            // Done, under way, not started: drawn marks.
            var mark = Icons.View(entry.Status switch { "completed" => Icons.Check, "in_progress" => Icons.Chevron, _ => Icons.Circle }, 12);
            mark.VerticalAlignment = VerticalAlignment.Top;
            mark.Margin = new Thickness(0, 3, 6, 0);
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            row.Children.Add(new TextBlock
            {
                Text = entry.Content,
                TextWrapping = TextWrapping.Wrap,
                Opacity = entry.Status == "completed" ? 0.55 : 1,
                TextDecorations = entry.Status == "completed" ? TextDecorations.Strikethrough : null,
            });
            _planList.Children.Add(row);
        }

        var done = plan.Count(e => e.Status == "completed");
        _planTitle.Text = L.T("agents.plan.title", "PLAN · {0} of {1}", done, plan.Count);
        _planCard.IsVisible = plan.Count > 0 && done < plan.Count;
        UpdateOptions();
    }

    /// <summary>A link in an answer: a file opens in the editor (at its line); web addresses go to the browser.</summary>
    private bool OpenLink(string link)
    {
        if (link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || link.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var (path, line) = ChatLinks.Parse(link);
        path = path.Replace('/', System.IO.Path.DirectorySeparatorChar);
        if (!File.Exists(path))
        {
            _host.SetStatus(L.T("agents.fileNotFound", "File not found:") + path);
            return true;
        }

        _ = line is { } l ? _host.OpenFileAtAsync(path, Math.Max(0, l - 1), 0) : _host.OpenFileAsync(path);
        return true;
    }

    private void OnThemeChanged()
    {
        foreach (var view in _views.Values.OfType<AgentMessageView>())
        {
            view.Redraw();
        }
    }

    /// <summary>Follows the stream only while the user is at the bottom (reading above is not disturbed).</summary>
    private bool IsScrolledToEnd() => _scroll.Offset.Y + _scroll.Viewport.Height >= _scroll.Extent.Height - 32;

    private void ScrollToEndLater() => Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);

    // ---------- the agent's questions ----------

    private void ShowPermission(PendingPermission pending)
    {
        if (pending.IsAnswered)
        {
            return;
        }

        var request = pending.Request;
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        title.Children.Add(Ui.Icon(ToolRow.IconOf(request.Kind ?? "other"), 14, "Ide.Accent"));
        title.Children.Add(new TextBlock { Text = L.T("agents.permission.title", "{0} asks for permission", _agentName.Text), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        var card = new StackPanel { Spacing = 8 };
        card.Children.Add(title);
        var what = request.Command ?? request.Title ?? request.Kind ?? L.T("agents.permission.action", "an action");
        card.Children.Add(new Border
        {
            Classes = { "surface" },
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(6),
            Child = new ScrollViewer
            {
                MaxHeight = 160,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new SelectableTextBlock { Text = what, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.CodeFont }.WithFontSize(UiFont.Medium),
            },
        });
        foreach (var diff in request.Diffs)
        {
            card.Children.Add(new TextBlock { Classes = { "caption" }, Text = (diff.OldText is null ? L.T("agents.permission.newFile", "new file:") : L.T("agents.permission.changes", "changes:")) + diff.Path, TextWrapping = TextWrapping.Wrap });
        }

        var border = new Border { Classes = { "banner" }, Margin = new Thickness(0, 0, 0, 6), Child = card };
        var buttons = new WrapPanel();
        var others = new List<PermissionOption>();
        foreach (var option in request.Options)
        {
            var label = option.Kind switch { "allow_once" => L.T("agents.permission.allow", "Allow"), "reject_once" => L.T("agents.permission.reject", "Deny"), _ => null };
            if (label is null)
            {
                others.Add(option);
                continue;
            }

            var button = new Button { Content = label, Margin = new Thickness(0, 0, 6, 0), MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (option.Kind == "allow_once")
            {
                button.Classes.Add("primary");
            }

            ToolTip.SetTip(button, option.Name);
            var id = option.OptionId;
            button.Click += (_, _) => Answer(pending, id, border);
            buttons.Children.Add(button);
        }

        if (others.Count > 0)
        {
            var more = new Button { Classes = { "flat" }, Content = L.T("agents.permission.more", "More…") };
            more.Click += (_, _) =>
            {
                var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
                foreach (var option in others)
                {
                    var item = new MenuItem
                    {
                        Header = option.Kind switch
                        {
                            "allow_always" => L.T("agents.permission.allowAlways", "Always Allow This"),
                            "reject_always" => L.T("agents.permission.rejectAlways", "Always Deny This"),
                            _ => option.Name,
                        },
                    };
                    ToolTip.SetTip(item, option.Name);
                    var id = option.OptionId;
                    item.Click += (_, _) => Answer(pending, id, border);
                    menu.Items.Add(item);
                }

                menu.ShowAt(more);
            };
            buttons.Children.Add(more);
        }

        card.Children.Add(buttons);
        _permissions.Children.Add(border);
        _ = pending.Answer.ContinueWith(_ => Dispatcher.UIThread.Post(() => _permissions.Children.Remove(border)));
    }

    private void Answer(PendingPermission pending, string optionId, Control card)
    {
        pending.Choose(optionId);
        _permissions.Children.Remove(card);
    }

    // ---------- input ----------

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            SendOrStop();
        }
        else if (e.Key == Key.Escape && _chat.IsTurnRunning)
        {
            e.Handled = true;
            _chat.StopTurn();
        }
    }

    private void SendOrStop()
    {
        if (_chat.IsTurnRunning)
        {
            _chat.StopTurn();
            return;
        }

        var text = _input.Text ?? "";
        if (!string.IsNullOrWhiteSpace(text))
        {
            _input.Text = "";
            Send(text);
        }
    }

    private void Send(string text)
    {
        var active = _host.Editor.Active;
        var files = _files.ToList();
        _files.Clear();
        _ = _chat.SendAsync(text, _attachFile && active is not null, _attachSelection && active is { Selection.Length: > 0 }, files);
        _input.Focus();
    }

    private static Button IconButton(string icon, string tip, Action click)
    {
        var button = new Button { Classes = { "flat" }, Padding = new Thickness(6), Content = Ui.Icon(icon, 14) };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }
}
