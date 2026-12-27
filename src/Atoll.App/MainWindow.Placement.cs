using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Atoll.Core.Settings;

namespace Atoll.App;

/// <summary>
/// The window's size and place: remembered when it closes, brought back at the next start, and never larger
/// than the screen. In a narrow window the texts of the top bar get shorter.
/// </summary>
public partial class MainWindow
{
    private WindowPlacement? _normalPlace;

    /// <summary>
    /// The hint of the "Minimize" button comes with a delay, when the window is already gone from the screen: it
    /// would stay behind as a visible window of a minimized IDE.
    /// </summary>
    static MainWindow() => ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, e) =>
    {
        if (GetTopLevel(control) is Window { WindowState: WindowState.Minimized })
        {
            e.Cancel = true;
        }
    });

    /// <summary>Before the window is shown, so it does not jump.</summary>
    private void InitPlacement()
    {
        var screens = Screens.All
            .OrderByDescending(s => s.IsPrimary)
            .Select(s => new WindowPlacement.Screen(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height, s.Scaling))
            .ToList();
        if (WindowPlacement.Fit(_settings.Window, screens) is { } place)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(place.X, place.Y);
            (Width, Height) = (place.Width, place.Height);
            if (place.Maximized)
            {
                WindowState = WindowState.Maximized;
            }

            _normalPlace = place;
        }
        else if (screens.Count > 0)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            (Width, Height) = WindowPlacement.FitSize(Width, Height, screens[0]);
        }

        InitRestoreOnActivate();
        PositionChanged += (_, _) => RememberPlaceSoon();
        SizeChanged += (_, e) =>
        {
            RememberPlaceSoon();
            FitTopBar(e.NewSize.Width);
        };
    }

    /// <summary>
    /// A click on the taskbar icon must open a minimized window. When it was minimized by a click on that same icon,
    /// the taskbar only makes our window active and leaves it minimized; the next click opened it. An active window
    /// that is not on the screen is of no use to anybody, so it restores itself.
    /// </summary>
    private void InitRestoreOnActivate()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const uint wmActivate = 0x0006;
        Win32Properties.AddWndProcHookCallback(this, (IntPtr _, uint message, IntPtr wParam, IntPtr _, ref bool _) =>
        {
            // Low word: activated (not 0) or deactivated; high word: the window is minimized.
            var value = (uint)(wParam.ToInt64() & 0xFFFFFFFF);
            if (message == wmActivate && (value & 0xFFFF) != 0 && value >> 16 != 0)
            {
                // Later: when Windows restores the window itself, it has done so by then.
                Dispatcher.UIThread.Post(() =>
                {
                    if (WindowState == WindowState.Minimized && IsActive)
                    {
                        WindowState = WindowState.Normal; // SW_RESTORE: a maximized window comes back maximized
                    }
                });
            }

            return IntPtr.Zero;
        });
    }

    /// <summary>Later, because the size of a window being maximized arrives before its new state.</summary>
    private void RememberPlaceSoon() => Dispatcher.UIThread.Post(() =>
    {
        if (WindowState == WindowState.Normal && IsVisible)
        {
            _normalPlace = new WindowPlacement { X = Position.X, Y = Position.Y, Width = ClientSize.Width, Height = ClientSize.Height };
        }
    }, DispatcherPriority.Background);

    private void SavePlacement()
    {
        if (_normalPlace is { } place)
        {
            place.Maximized = WindowState == WindowState.Maximized;
            _settings.Window = place;
        }
    }

    private void FitTopBar(double width)
    {
        ProjectName.MaxWidth = Math.Clamp(width * 0.18, 90, 260);
        RunTargetText.MaxWidth = Math.Clamp(width * 0.14, 80, 200);
    }
}
