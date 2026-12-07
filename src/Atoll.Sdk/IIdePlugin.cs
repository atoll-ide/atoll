namespace Atoll.Sdk;

/// <summary>
/// Entry point of a plugin. The IDE creates it once (parameterless constructor) when the plugin
/// is enabled and calls <see cref="Activate"/> on the UI thread. Everything the plugin adds goes
/// through the host, so <see cref="Deactivate"/> can take it all away again.
/// </summary>
public interface IIdePlugin
{
    /// <summary>Adds the plugin's panels, commands and event handlers.</summary>
    void Activate(IIdeHost host);

    /// <summary>
    /// The user turned the plugin off: remove everything added in <see cref="Activate"/> (dispose
    /// the handles, unsubscribe from events, close own views) and stop background work.
    /// The assembly itself stays loaded until the IDE restarts.
    /// </summary>
    void Deactivate();
}
