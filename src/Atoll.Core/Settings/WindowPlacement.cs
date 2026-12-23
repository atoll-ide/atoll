using System;
using System.Collections.Generic;

namespace Atoll.Core.Settings;

/// <summary>
/// Where the window was: the top left corner in screen pixels, the size in interface units (they do not
/// depend on the screen's scale). While it is maximized — the place it returns to.
/// </summary>
public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    /// <summary>A screen's part without the taskbar, in pixels, and its scale (1.25 — 125 %).</summary>
    public readonly record struct Screen(int X, int Y, int Width, int Height, double Scale);

    /// <summary>
    /// The saved place moved and shrunk so that the whole window is on a screen: the monitor may be gone or
    /// have another resolution. Null when there is nothing usable saved or no screen holds its title bar.
    /// </summary>
    public static WindowPlacement? Fit(WindowPlacement? saved, IReadOnlyList<Screen> screens)
    {
        if (saved is null || !(saved.Width >= 200) || !(saved.Height >= 200))
        {
            return null;
        }

        foreach (var screen in screens)
        {
            var scale = screen.Scale > 0 ? screen.Scale : 1;
            var middle = saved.X + saved.Width * scale / 2;
            // The invisible frame lets a window's corner be a few pixels outside.
            if (middle < screen.X || middle >= screen.X + screen.Width || saved.Y < screen.Y - 20 || saved.Y >= screen.Y + screen.Height - 40)
            {
                continue;
            }

            var (width, height) = FitSize(saved.Width, saved.Height, screen);
            return new WindowPlacement
            {
                X = Into(saved.X, width * scale, screen.X, screen.Width),
                Y = Into(saved.Y, height * scale, screen.Y, screen.Height),
                Width = width,
                Height = height,
                Maximized = saved.Maximized,
            };
        }

        return null;
    }

    /// <summary>A window size that is not larger than the screen.</summary>
    public static (double Width, double Height) FitSize(double width, double height, Screen screen)
    {
        var scale = screen.Scale > 0 ? screen.Scale : 1;
        return (Math.Min(width, screen.Width / scale), Math.Min(height, screen.Height / scale));
    }

    private static int Into(int position, double size, int start, int length) =>
        (int)Math.Max(start, Math.Min(position, start + length - size));
}
