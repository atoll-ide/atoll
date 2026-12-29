using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Media;
using Avalonia.Platform;

namespace Atoll.App.Theme;

/// <summary>
/// The colors of a Windows contrast theme. While one is on the IDE uses them instead of its own theme,
/// which is not changed and comes back afterwards.
/// </summary>
public static class HighContrast
{
    private const int Window = 5, WindowText = 8, GrayText = 17, HotLight = 26, Highlight = 13;

    /// <summary>The contrast theme as our colors; null while none is on (or not on Windows).</summary>
    public static ThemeColors? Current(IPlatformSettings? platform) =>
        OperatingSystem.IsWindows() && platform?.GetColorValues().ContrastPreference == ColorContrastPreference.High
            ? From(SystemColor)
            : null;

    /// <summary>Few colors on purpose: the code is told apart by links, disabled text and the text color only.</summary>
    internal static ThemeColors From(Func<int, Color> system)
    {
        var text = system(WindowText);
        var link = system(HotLight);
        return new ThemeColors
        {
            Background = system(Window),
            Text = text,
            Accent = system(Highlight),
            KeywordColor = link,
            TypeColor = link,
            CommentColor = system(GrayText),
            StringColor = text,
            FunctionColor = text,
            NumberColor = text,
        };
    }

    [SupportedOSPlatform("windows")]
    private static Color SystemColor(int index)
    {
        var bgr = GetSysColor(index);
        return Color.FromRgb((byte)bgr, (byte)(bgr >> 8), (byte)(bgr >> 16));
    }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
}
