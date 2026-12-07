using System;

namespace Atoll.App.Common;

/// <summary>Runs an action once when disposed: the handle returned for registrations.</summary>
public sealed class ActionDisposable : IDisposable
{
    private Action? _dispose;

    public ActionDisposable(Action dispose) => _dispose = dispose;

    public void Dispose()
    {
        _dispose?.Invoke();
        _dispose = null;
    }
}
