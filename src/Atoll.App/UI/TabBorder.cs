using System;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Atoll.App.UI;

/// <summary>A tab of the editor or the terminal: looks like a border, and a screen reader knows it is a tab and can open it.</summary>
public sealed class TabBorder : Border
{
    public static readonly RoutedEvent<RoutedEventArgs> InvokedEvent =
        RoutedEvent.Register<TabBorder, RoutedEventArgs>(nameof(Invoked), RoutingStrategies.Direct);

    /// <summary>Opened by a screen reader, not with the mouse.</summary>
    public event EventHandler<RoutedEventArgs>? Invoked
    {
        add => AddHandler(InvokedEvent, value);
        remove => RemoveHandler(InvokedEvent, value);
    }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(TabBorder owner) : ControlAutomationPeer(owner), IInvokeProvider
    {
        public void Invoke() => owner.RaiseEvent(new RoutedEventArgs(InvokedEvent, owner));

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TabItem;

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }
}
