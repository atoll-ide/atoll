using System;
using System.Linq;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.App.Editor;
using Atoll.App.Theme;
using Atoll.App.UI;

namespace Atoll.App;

/// <summary>Theme: the "Внешний вид" tab and applying colors to the window and editor.</summary>
public partial class MainWindow
{
    private ThemePanel _themePanel = null!;
    private DispatcherTimer _themeSaveTimer = null!;
    private bool _applyScheduled;
    private string? _appliedSyntaxKey;
    private DerivedPalette? _palette;

    private void InitTheme()
    {
        var saved = ThemeStore.Load();
        _themePanel = saved is { } s
            ? new ThemePanel(s.Colors, s.Modified)
            : new ThemePanel(ThemePresets.Dark, modified: false);
        _themePanel.ThemeChanged += ScheduleApplyTheme;

        // Save shortly after the last change, not on every pointer move.
        _themeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _themeSaveTimer.Tick += (_, _) =>
        {
            _themeSaveTimer.Stop();
            ThemeStore.Save(_themePanel.Colors, _themePanel.IsModified);
        };

        ApplyTheme(save: false);
        if (Application.Current?.PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(() => ApplyTheme(save: false)); // a contrast theme on or off
        }
    }

    /// <summary>Applies the theme once after pending input instead of on every pointer move.</summary>
    private void ScheduleApplyTheme()
    {
        if (_applyScheduled)
        {
            return;
        }

        _applyScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _applyScheduled = false;
            ApplyTheme(save: true);
        }, DispatcherPriority.Background);
    }

    private void ApplyTheme(bool save)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var system = HighContrast.Current(app.PlatformSettings);
        var colors = system ?? _themePanel.Colors;
        var palette = ThemeEngine.Apply(app, colors, highContrast: system is not null);
        _palette = palette;
        ForEachGroup(ApplyEditorBrushes);
        ApplyTerminalPalette(palette);

        // Re-coloring the code is the expensive part, so do it only when a color it uses changed.
        var syntaxKey = colors.SyntaxKey();
        if (syntaxKey != _appliedSyntaxKey)
        {
            _appliedSyntaxKey = syntaxKey;
            ForEachGroup(() =>
            {
                _highlighter.SetTheme(colors);
                ShowSemantics();
            });
        }

        _themePanel.ShowPalette(palette, 0, highContrast: system is not null);
        RaiseThemeChanged();

        if (save)
        {
            _themeSaveTimer.Stop();
            _themeSaveTimer.Start();
        }
    }

    /// <summary>
    /// Gives the line numbers some air: space on the left, a clear gap before the code,
    /// and no dotted separator line. Re-applied when AvaloniaEdit recreates its margins.
    /// </summary>
    private void StyleEditorMargins()
    {
        foreach (var margin in Editor.TextArea.LeftMargins)
        {
            if (margin is AvaloniaEdit.Editing.LineNumberMargin numbers)
            {
                numbers.Margin = new Thickness(14, 0, 10, 0);
            }
            else if (AvaloniaEdit.Editing.DottedLineMargin.IsDottedLineMargin(margin))
            {
                // Keep it as spacing, but invisible: the gap alone separates numbers from code.
                margin.Opacity = 0;
                margin.Margin = new Thickness(0, 0, 8, 0);
            }
        }
    }

    /// <summary>
    /// Editor colors that belong to our theme, not to TextMate. Re-applied after TextMate
    /// applies its theme, because it may overwrite background, selection and line numbers.
    /// </summary>
    private void ApplyEditorBrushes()
    {
        if (_palette is not { } p)
        {
            return;
        }

        Editor.Background = Brushes.Transparent;
        Editor.TextArea.SelectionBrush = new SolidColorBrush(p.Selection);
        Editor.LineNumbersForeground = new SolidColorBrush(p.TextMuted);
        // Links (http://…) default to a fixed dark blue, unreadable on dark themes.
        Editor.TextArea.TextView.LinkTextForegroundBrush = new SolidColorBrush(p.Accent);
        StyleFoldingMargin();
        StyleGutterMargins();
        ApplyEditorSettingsBrushes();
        ApplyFindBrushes(p);
    }
}
