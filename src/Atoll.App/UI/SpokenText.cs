using System;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Atoll.App.UI;

/// <summary>
/// Text only for a screen reader: takes no place on the screen, and what is put into it is said. Until a reader
/// asks for it (<see cref="IsHeard"/>) there is nothing to prepare the text for.
/// </summary>
public sealed class SpokenText : Control
{
    private string _text = "";

    public SpokenText()
    {
        Width = Height = 1;
        IsHitTestVisible = false;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
    }

    public bool IsHeard { get; private set; }

    /// <summary>A reader came.</summary>
    public event Action? Heard;

    public void Say(string text)
    {
        if (!IsHeard || text.Length == 0)
        {
            return;
        }

        if (text == _text)
        {
            text += " "; // the same again is not a change
        }

        var old = _text;
        _text = text;
        ControlAutomationPeer.CreatePeerForElement(this).RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, old, text);
    }

    protected override AutomationPeer OnCreateAutomationPeer()
    {
        IsHeard = true;
        Heard?.Invoke();
        return new Peer(this);
    }

    private sealed class Peer(SpokenText owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string? GetNameCore() => owner._text;

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }
}
