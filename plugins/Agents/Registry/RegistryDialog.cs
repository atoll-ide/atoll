using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AgentsPlugin.Registry;

/// <summary>
/// "Other Agents": the agents of the ACP registry — who makes each, its license, what it is — with a search. One
/// that the IDE cannot install here is shown with the reason and cannot be chosen. Returns the chosen agent, or null.
/// </summary>
internal sealed class RegistryDialog : IdeDialog
{
    private readonly ListBox _list;
    private readonly Button _add;

    public RegistryDialog(IReadOnlyList<RegistryAgent> agents)
        : this(agents, new StackPanel { Spacing = 8 })
    {
    }

    private RegistryDialog(IReadOnlyList<RegistryAgent> agents, StackPanel content)
        : base(L.T("agents.registry.title", "Other Agents"), content)
    {
        content.Children.Add(Message(L.T("agents.registry.intro",
            "Agents of the Agent Client Protocol registry (agentclientprotocol.com). Each is made by its own company or author and works under its own license and terms; it is installed into the IDE's folder after you see what is downloaded.")));

        var filter = new TextBox { Classes = { "sideInput" }, PlaceholderText = L.T("agents.registry.find", "Find an agent") };
        content.Children.Add(filter);

        _list = new ListBox { Height = 360, Classes = { "tree" } };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        content.Children.Add(_list);

        void Fill()
        {
            var text = (filter.Text ?? "").Trim();
            _list.ItemsSource = agents
                .Where(a => text.Length == 0
                            || a.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                            || a.Authors.Any(x => x.Contains(text, StringComparison.OrdinalIgnoreCase))
                            || (a.Description?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (AcpRegistry.Models(a.Id)?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
                .Select(Row)
                .ToList();
        }

        filter.TextChanged += (_, _) => Fill();
        Fill();

        _add = AddButton(L.T("agents.registry.add", "Add"), primary: true, () => Close(Selected));
        _add.IsEnabled = false;
        AddButton(L.T("agents.registry.cancel", "Cancel"), primary: false, Cancel);
        _list.SelectionChanged += (_, _) => _add.IsEnabled = Selected is { CannotInstall: null };
        _list.DoubleTapped += (_, _) =>
        {
            if (Selected is { CannotInstall: null } agent)
            {
                Close(agent);
            }
        };
    }

    private RegistryAgent? Selected => (_list.SelectedItem as Control)?.Tag as RegistryAgent;

    private static Control Row(RegistryAgent agent)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 5), Tag = agent };
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.Inlines!.Add(new Avalonia.Controls.Documents.Run(agent.Name) { FontWeight = FontWeight.SemiBold });
        var by = string.Join(" · ", new[] { agent.Authors.Count > 0 ? string.Join(", ", agent.Authors) : null, agent.License }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (by.Length > 0)
        {
            title.Inlines.Add(new Avalonia.Controls.Documents.Run("   " + by) { FontSize = 11 });
        }

        panel.Children.Add(title);
        if (agent.Description is { Length: > 0 } description)
        {
            panel.Children.Add(new TextBlock { Text = description, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, MaxHeight = 34 });
        }

        if (AcpRegistry.Models(agent.Id) is { } models)
        {
            panel.Children.Add(new TextBlock { Text = L.T("agents.registry.models", "Models: {0}", models), Classes = { "caption" }, TextWrapping = TextWrapping.Wrap });
        }

        if (agent.CannotInstall is { } why)
        {
            panel.Opacity = 0.55;
            panel.Children.Add(new TextBlock { Text = why, Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, FontStyle = FontStyle.Italic });
        }

        ToolTip.SetTip(panel, agent.Website);
        return panel;
    }

    protected override void Cancel() => Close(null);
}
