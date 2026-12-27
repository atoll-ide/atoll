using System.Collections.Generic;

namespace Atoll.Core.Commands;

/// <summary>The parts of the window F6 walks through, in this order.</summary>
public enum WindowPart { TopBar, Left, Editor, Terminal, Right }

public static class WindowParts
{
    /// <summary>
    /// The part after (or before) the one with the focus, in a circle over the parts that are on the screen.
    /// <paramref name="current"/> null: the focus is nowhere, F6 starts with the editor. Null: nowhere to go.
    /// </summary>
    public static WindowPart? Next(IReadOnlyCollection<WindowPart> shown, WindowPart? current, bool backward)
    {
        const int count = (int)WindowPart.Right + 1;
        if (current is null && Has(shown, WindowPart.Editor))
        {
            return WindowPart.Editor;
        }

        var from = (int)(current ?? WindowPart.Editor);
        for (var step = 1; step < count; step++)
        {
            var part = (WindowPart)((from + (backward ? count - step : step)) % count);
            if (Has(shown, part))
            {
                return part;
            }
        }

        return null;
    }

    private static bool Has(IReadOnlyCollection<WindowPart> shown, WindowPart part)
    {
        foreach (var p in shown)
        {
            if (p == part)
            {
                return true;
            }
        }

        return false;
    }
}
