namespace Atoll.App.Theme;

/// <summary>
/// Slider values of the optional generator, which fills background, text and accent
/// from a hue. Syntax colors are not touched by the generator.
/// </summary>
public sealed class GeneratorSettings
{
    /// <summary>Hue of backgrounds, degrees 0..360.</summary>
    public double Hue { get; set; } = 260;

    /// <summary>Hue of the accent color, degrees 0..360.</summary>
    public double AccentHue { get; set; } = 265;

    /// <summary>How colorful the UI is, 0..1.</summary>
    public double Saturation { get; set; } = 0.35;

    /// <summary>Text-to-background contrast, 0..1.</summary>
    public double Contrast { get; set; } = 0.5;

    public bool Dark { get; set; } = true;
}
