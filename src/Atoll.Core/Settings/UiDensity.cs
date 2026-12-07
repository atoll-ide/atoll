using System;
using Atoll.Core.Localization;

namespace Atoll.Core.Settings;

/// <summary>
/// Sizes of the interface for one density: fonts of the UI (not the editor's), row heights of lists and
/// the tree, and how much vertical padding buttons, tabs and inputs get. "Normal" is the look the IDE
/// always had; the other two move every size a step down or up.
/// </summary>
public sealed record DensityMetrics(
    double FontSize,
    double SmallFontSize,
    double MediumFontSize,
    double LargeFontSize,
    double RowHeight,
    double SearchRowHeight,
    double PaletteRowHeight,
    double WindowButtonHeight,
    double PaddingDelta);

public static class UiDensity
{
    public const int Compact = -1;
    public const int Normal = 0;
    public const int Spacious = 1;

    /// <summary>Names for the switch, from compact to spacious.</summary>
    public static readonly (int Value, string Title)[] Choices =
    [
        (Compact, L.T("density.compact", "Compact")),
        (Normal, L.T("density.normal", "Normal")),
        (Spacious, L.T("density.spacious", "Spacious")),
    ];

    public static int Clamp(int density) => Math.Clamp(density, Compact, Spacious);

    public static DensityMetrics For(int density) => Clamp(density) switch
    {
        Compact => new DensityMetrics(12, 10.5, 11, 13, 21, 19, 24, 26, -2),
        Spacious => new DensityMetrics(14, 12, 13, 15, 28, 26, 32, 34, 2),
        _ => new DensityMetrics(13, 11, 12, 14, 24, 22, 28, 30, 0),
    };

    /// <summary>A vertical padding of the "normal" look, moved by the density but never below 1 px.</summary>
    public static double Pad(double normal, DensityMetrics metrics) => Math.Max(1, normal + metrics.PaddingDelta);
}
