using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Atoll.App.Theme;
using Atoll.Core.Commands;

namespace Atoll.App.Tests;

/// <summary>The window without a mouse and with a screen reader.</summary>
[Collection(WindowTests.Name)]
public class AccessibilityTests(WindowFixture fixture)
{
    [Theory]
    [InlineData(null)]
    [InlineData("search.inFiles")]
    [InlineData("view.problems")]
    [InlineData("settings.appearance")]
    [InlineData("settings.editor")]
    [InlineData("settings.keys")]
    [InlineData("settings.plugins")]
    [InlineData("settings.tools")]
    public void Everything_the_keyboard_reaches_has_a_name(string? command) => fixture.On(w =>
    {
        if (command is not null)
        {
            Assert.True(w.RunCommandForTests(command), $"no command {command}");
            WindowFixture.Settle();
        }

        var nameless = w.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled && (c.Focusable || c is Button)
                        && c is not (Window or ScrollViewer or SelectableTextBlock { Text: null or "" })
                        && AutomationProperties.GetAccessibilityView(c) != AccessibilityView.Raw)
            .Where(c => ControlAutomationPeer.CreatePeerForElement(c).GetName() is not { Length: > 0 } name || name.StartsWith("Atoll.", StringComparison.Ordinal))
            .Select(c => $"{c.GetType().Name}#{c.Name} in {c.GetVisualAncestors().OfType<Control>().FirstOrDefault(a => a.Name is { Length: > 0 })?.Name}")
            .ToList();
        Assert.True(nameless.Count == 0, "Without a name (AutomationProperties.Name, a tooltip or a hint): " + string.Join(", ", nameless.Distinct()));
        return 0;
    });

    [Fact]
    public void F6_walks_around_the_window_and_Esc_comes_back_to_the_code() => fixture.On(w =>
    {
        w.ShowFileForTests();
        Assert.True(w.FocusPartForTests(WindowPart.Editor));
        var visited = new List<WindowPart?>();
        for (var i = 0; i < 3; i++)
        {
            Press(w, Key.F6);
            visited.Add(w.FocusedPartForTests);
        }

        Assert.Equal(new WindowPart?[] { WindowPart.TopBar, WindowPart.Left, WindowPart.Editor }, visited);
        Press(w, Key.F6, RawInputModifiers.Shift);
        Assert.Equal(WindowPart.Left, w.FocusedPartForTests);
        Press(w, Key.Escape);
        Assert.Equal(WindowPart.Editor, w.FocusedPartForTests);
        return 0;
    });

    [Fact]
    public void The_code_is_read_line_by_line() => fixture.On(w =>
    {
        w.ShowFileForTests();
        w.FocusPartForTests(WindowPart.Editor);
        var area = Assert.IsAssignableFrom<Control>(w.FocusManager!.GetFocusedElement());
        var peer = ControlAutomationPeer.CreatePeerForElement(area);
        var said = new List<object?>();
        peer.PropertyChanged += (_, e) => said.Add(e.NewValue);
        Press(w, Key.Home, RawInputModifiers.Control);
        Press(w, Key.Down);
        Press(w, Key.Right); // the same line: nothing new to read

        Assert.Equal(AutomationControlType.Edit, peer.GetAutomationControlType());
        Assert.Equal("second line", peer.GetProvider<IValueProvider>()!.Value);
        Assert.Equal("second line", Assert.Single(said));
        return 0;
    });

    [Fact]
    public void A_contrast_theme_gives_its_own_colors()
    {
        // "Aquatic" of Windows 11
        var colors = HighContrast.From(i => Color.Parse(i switch { 5 => "#202020", 8 => "#FFFFFF", 17 => "#A6A6A6", 26 => "#75E9FC", _ => "#8EE3F0" }));
        var palette = ThemeEngine.Derive(colors, highContrast: true);

        Assert.Equal(Color.Parse("#202020"), palette.IslandBg);
        Assert.Equal(palette.IslandBg, palette.WindowBg);
        Assert.Equal(Colors.White, palette.Border);
        Assert.True(palette.MutedContrast >= 7);
        Assert.NotEqual(Colors.White, ThemeEngine.Derive(colors).Border);
    }

    private static void Press(Window w, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        w.KeyPress(key, modifiers, PhysicalKey.None, null);
        w.KeyRelease(key, modifiers, PhysicalKey.None, null);
        WindowFixture.Settle();
    }
}
