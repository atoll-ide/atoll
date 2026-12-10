using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Atoll.Sdk.UI;

namespace AgentsPlugin.Chat;

/// <summary>Done and failed marks of the agent's steps: drawn icons in front of a short text, not "✓" / "✗" glyphs.</summary>
internal static class StatusMarks
{
    public const string Done = Icons.Check;
    public const string Failed = Icons.Error;

    private static readonly IBrush FailedBrush = new ImmutableSolidColorBrush(Color.Parse("#F14C4C"));

    /// <summary>The text block shows the icon (none for null) and the text after it.</summary>
    public static void Set(TextBlock block, string? icon, string text)
    {
        var inlines = block.Inlines ??= new InlineCollection();
        inlines.Clear();
        if (icon is not null)
        {
            var view = icon == Failed ? Icons.View(icon, 12, FailedBrush) : Icons.View(icon, 12);
            inlines.Add(new InlineUIContainer(view) { BaselineAlignment = BaselineAlignment.Center });
        }

        if (text.Length > 0)
        {
            inlines.Add(new Run(text));
        }
    }
}
