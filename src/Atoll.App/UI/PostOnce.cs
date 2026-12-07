using System;
using Avalonia.Threading;

namespace Atoll.App.UI;

/// <summary>
/// Runs an action on the UI thread after the current work is done; requests made before it runs are
/// merged into one call. For reactions to AvaloniaEdit events (ScrollOffsetChanged) that are raised
/// in the middle of its own work, e.g. a document change, when the line layout does not exist yet.
/// </summary>
public sealed class PostOnce
{
    private readonly Action _action;
    private readonly DispatcherPriority _priority;
    private bool _posted;

    public PostOnce(Action action, DispatcherPriority? priority = null)
    {
        _action = action;
        _priority = priority ?? DispatcherPriority.Render;
    }

    public void Request()
    {
        if (_posted)
        {
            return;
        }

        _posted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _posted = false;
            _action();
        }, _priority);
    }
}
