using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Atoll.App.Theme;
using Atoll.Core.Settings;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.App.UI;

/// <summary>
/// Theme settings: miniatures of the built-in themes (dark, light) and of the user's own ones
/// (saved from here, deletable), three base colors (the rest is derived), six syntax colors,
/// the generator's color sliders and shape on top, exact colors and syntax under "Тонкая настройка".
/// </summary>
public sealed class ThemePanel : StackPanel
{
    private readonly TextBlock _nameText;
    private readonly List<ThemePreviewCard> _cards = new();
    private readonly List<ThemePreviewCard> _vsCodeCards = new();
    private readonly Button _vsCodeToggle;
    private readonly TextBlock _vsCodeNote;
    private readonly UniformGrid _vsCodeGallery;
    private bool _vsCodeLoaded;
    private bool _vsCodeLoading;
    private readonly UniformGrid _gallery;
    private readonly StackPanel _saveRow;
    private readonly Button _saveButton;
    private readonly List<IdeSlider> _sliders = new();

    private readonly ColorEditorRow _background;
    private readonly ColorEditorRow _text;
    private readonly ColorEditorRow _accent;
    private readonly Dictionary<SyntaxGroup, ColorEditorRow> _syntaxRows = new();
    private readonly TextBlock _syntaxNote;

    private readonly IdeSlider _radius;
    private readonly IdeSlider _gap;
    private readonly TextBlock _radiusValue;
    private readonly TextBlock _gapValue;

    private readonly List<Button> _densityButtons = new();

    private readonly StackPanel _derived;
    private readonly TextBlock _contrastText;

    private readonly GeneratorSettings _generator = new();
    private readonly IdeSlider _genHue;
    private readonly IdeSlider _genAccentHue;
    private readonly IdeSlider _genSaturation;
    private readonly IdeSlider _genContrast;
    private readonly TextBlock _genHueValue;
    private readonly TextBlock _genAccentHueValue;
    private readonly TextBlock _genSaturationValue;
    private readonly TextBlock _genContrastValue;

    private bool _syncing;

    /// <summary>Raised after any change made by the user.</summary>
    public event Action? ThemeChanged;

    public ThemeColors Colors { get; private set; }

    /// <summary>True when the theme differs from the preset it started from.</summary>
    public bool IsModified { get; private set; }

    public ThemePanel(ThemeColors initial, bool modified)
    {
        Colors = initial.Clone();
        IsModified = modified;
        Margin = new Thickness(12);
        Spacing = 2;

        // ---- Header: name, save while changed ----
        Children.Add(Header(L.T("theme.header", "THEME")));
        _nameText = new TextBlock
        {
            Classes = { "caption" },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _saveButton = new Button { Content = L.T("theme.save", "Save"), Classes = { "primary" } };
        ToolTip.SetTip(_saveButton, L.T("theme.save.tip", "Write the changes into this theme"));
        _saveButton.Click += (_, _) => SaveToLibrary(Colors.Name);
        var saveAs = new Button { Content = L.T("theme.saveAs", "Save as New…") };
        ToolTip.SetTip(saveAs, L.T("theme.saveAs.tip", "Add a thumbnail with your colors — it can then be chosen and deleted"));
        saveAs.Click += (_, _) => _ = SaveAsNewAsync();
        _saveRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
        _saveRow.Children.Add(_saveButton);
        _saveRow.Children.Add(saveAs);

        // The buttons sit on the name's line, and the line keeps its height: when they appear (first
        // change, often in the middle of dragging a slider) nothing below moves under the pointer.
        var nameLine = new DockPanel { MinHeight = 34, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_saveRow, Dock.Right);
        nameLine.Children.Add(_saveRow);
        nameLine.Children.Add(_nameText);
        Children.Add(nameLine);

        // ---- Gallery: built-in themes, then the user's own ----
        _gallery = new UniformGrid { Columns = 2 };
        Children.Add(_gallery);

        // ---- Color: the generator's sliders (OKLCH), the first thing to touch ----
        Children.Add(Header(L.T("theme.color", "COLOR"), top: 16));
        Children.Add(new TextBlock
        {
            Classes = { "caption" },
            TextWrapping = TextWrapping.Wrap,
            Text = L.T("theme.color.hint", "The sliders recompute the background, text and accent: light ones for a light theme, dark ones for a dark theme. Syntax colors are not touched."),
            Margin = new Thickness(0, 0, 0, 8)
        });

        _genHue = AddSlider(this, L.T("theme.hue", "Background hue"), 0, 360, out _genHueValue,
            trackBrush: () => HueGradient(0.45, 0.85),
            thumbColor: v => Hsv.ToColor(v, 0.45, 0.85));
        _genAccentHue = AddSlider(this, L.T("theme.accentHue", "Accent hue"), 0, 360, out _genAccentHueValue,
            trackBrush: () => HueGradient(0.75, 0.95),
            thumbColor: v => Hsv.ToColor(v, 0.75, 0.95));
        _genSaturation = AddSlider(this, L.T("theme.saturation", "Saturation"), 0, 100, out _genSaturationValue,
            trackBrush: () => TwoColorGradient(
                Hsv.ToColor(_generator.AccentHue, 0, 0.6),
                Hsv.ToColor(_generator.AccentHue, 0.8, 0.9)),
            thumbColor: v => Hsv.ToColor(_generator.AccentHue, v / 100 * 0.8, 0.6 + v / 100 * 0.3));
        _genContrast = AddSlider(this, L.T("theme.contrast", "Contrast"), 0, 100, out _genContrastValue);

        _genHue.Value = _generator.Hue;
        _genAccentHue.Value = _generator.AccentHue;
        _genSaturation.Value = _generator.Saturation * 100;
        _genContrast.Value = _generator.Contrast * 100;
        UpdateGeneratorLabels();

        _genHue.Changed += OnGeneratorChanged;
        _genAccentHue.Changed += OnGeneratorChanged;
        _genSaturation.Changed += OnGeneratorChanged;
        _genContrast.Changed += OnGeneratorChanged;


        _contrastText = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap };
        Children.Add(new Border
        {
            Classes = { "surface" },
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(10),
            Child = _contrastText
        });

        // ---- Shape ----
        Children.Add(Header(L.T("theme.shape", "SHAPE"), top: 16));
        _radius = AddSlider(this, L.T("theme.radius", "Corner radius"), 0, 24, out _radiusValue);
        _gap = AddSlider(this, L.T("theme.gap", "Gap between islands"), 0, 20, out _gapValue);
        _radius.Changed += () =>
        {
            _radiusValue.Text = $"{_radius.Value:F0} px";
            if (_syncing) return;
            Colors.Radius = _radius.Value;
            MarkModified();
        };
        _gap.Changed += () =>
        {
            _gapValue.Text = $"{_gap.Value:F0} px";
            if (_syncing) return;
            Colors.Gap = _gap.Value;
            MarkModified();
        };

        Children.Add(new TextBlock { Text = L.T("theme.density", "Density"), Margin = new Thickness(0, 10, 0, 4) });
        var densityRow = new UniformGrid { Rows = 1 };
        foreach (var (value, title) in UiDensity.Choices)
        {
            var button = new Button
            {
                Content = title,
                Tag = value,
                Classes = { "segment" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(value == UiDensity.Compact ? 0 : 2, 0, value == UiDensity.Spacious ? 0 : 2, 0)
            };
            button.Click += (_, _) =>
            {
                if (Colors.Density == value) return;
                Colors.Density = value;
                UpdateDensityButtons();
                MarkModified();
            };
            _densityButtons.Add(button);
            densityRow.Children.Add(button);
        }

        Children.Add(densityRow);
        Children.Add(new TextBlock
        {
            Classes = { "caption" },
            TextWrapping = TextWrapping.Wrap,
            Text = L.T("theme.density.hint", "UI font size, row height in the tree and lists, padding of buttons and tabs. The editor font does not change."),
            Margin = new Thickness(0, 6, 0, 0)
        });

        // ---- Fine tuning (folded): exact colors, files, VS Code themes ----
        var fine = new StackPanel { Spacing = 2 };
        var import = new Button { Content = L.T("theme.import", "Import…") };
        ToolTip.SetTip(import, L.T("theme.import.tip", "Add a theme from a file: ours (.json) or a VS Code theme (*-color-theme.json)"));
        import.Click += (_, _) => _ = ImportAsync();
        var export = new Button { Content = L.T("theme.export", "Export…") };
        ToolTip.SetTip(export, L.T("theme.export.tip", "Save the current theme to a file, to move it or give it to someone"));
        export.Click += (_, _) => _ = ExportAsync();
        var transfer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        transfer.Children.Add(import);
        transfer.Children.Add(export);
        fine.Children.Add(transfer);

        // ---- Themes of an installed VS Code: looked for only when asked (reading them takes a moment) ----
        _vsCodeToggle = new Button { Content = VsCodeToggleContent(open: false), Classes = { "flat" }, Margin = new Thickness(-10, 6, 0, 0) };
        ToolTip.SetTip(_vsCodeToggle, L.T("theme.vscode.tip", "Themes of the installed VS Code and its extensions — read only, nothing is copied"));
        _vsCodeToggle.Click += (_, _) => _ = ToggleVsCodeThemesAsync();
        fine.Children.Add(_vsCodeToggle);
        _vsCodeNote = new TextBlock { Classes = { "caption" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 2, 0, 8) };
        fine.Children.Add(_vsCodeNote);
        _vsCodeGallery = new UniformGrid { Columns = 2, IsVisible = false };
        fine.Children.Add(_vsCodeGallery);

        // ---- Base colors ----
        fine.Children.Add(Header(L.T("theme.baseColors", "BASE COLORS"), top: 12));
        _background = AddColorRow(fine, L.T("theme.background", "Background"), c => Colors.Background = c);
        _text = AddColorRow(fine, L.T("theme.text", "Text"), c => Colors.Text = c);
        _accent = AddColorRow(fine, L.T("theme.accent", "Accent"), c => Colors.Accent = c);

        fine.Children.Add(new TextBlock
        {
            Classes = { "caption" },
            TextWrapping = TextWrapping.Wrap,
            Text = L.T("theme.derived.hint", "These shades are computed from the base colors (hover to see the name):"),
            Margin = new Thickness(0, 8, 0, 6)
        });
        _derived = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        fine.Children.Add(_derived);

        // ---- Syntax colors ----
        fine.Children.Add(Header(L.T("theme.syntax", "SYNTAX HIGHLIGHTING"), top: 16));
        _syntaxNote = new TextBlock
        {
            Classes = { "caption" },
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
            IsVisible = false
        };
        fine.Children.Add(_syntaxNote);
        foreach (var group in SyntaxGroups.All)
        {
            var g = group;
            _syntaxRows[g] = AddColorRow(fine, SyntaxGroups.Title(g), c => Colors.SetSyntax(g, c));
        }

        Children.Add(new Border { Height = 12 });
        Children.Add(CollapsibleSection(L.T("theme.fine", "Fine-tuning: exact colors, highlighting, import and export"), fine));

        RebuildGallery();
        SyncFromColors();
    }

    /// <summary>Updates derived swatches, contrast hint and slider colors.</summary>
    public void ShowPalette(DerivedPalette p, int syntaxFailures)
    {
        _derived.Children.Clear();
        AddDerivedSwatch(L.T("theme.derived.window", "Window background (behind the islands)"), p.WindowBg);
        AddDerivedSwatch(L.T("theme.derived.surface", "Surface (hover, blocks)"), p.Surface2);
        AddDerivedSwatch(L.T("theme.derived.border", "Borders"), p.Border);
        AddDerivedSwatch(L.T("theme.derived.muted", "Muted text"), p.TextMuted);
        AddDerivedSwatch(L.T("theme.derived.selection", "Selection"), p.Selection);

        var text =
            L.T("theme.contrast.text", "Text contrast: {0:F1}:1 — {1}\n", p.TextContrast, ThemeEngine.ContrastGrade(p.TextContrast)) +
            L.T("theme.contrast.muted", "Muted: {0:F1}:1 — {1}", p.MutedContrast, ThemeEngine.ContrastGrade(p.MutedContrast));
        if (syntaxFailures > 0)
        {
            text += L.T("theme.syntaxRecolorFailed", "\nCould not recolor syntax colors: {0}", syntaxFailures);
        }
        _contrastText.Text = text;

        foreach (var slider in _sliders)
        {
            slider.SetColors(p.Accent, p.Border);
        }
    }

    public void ApplyPreset(ThemeColors preset)
    {
        Colors = preset.Clone();
        IsModified = false;
        SyncFromColors();
        ThemeChanged?.Invoke();
    }

    private void OnGeneratorChanged()
    {
        _generator.Hue = _genHue.Value;
        _generator.AccentHue = _genAccentHue.Value;
        _generator.Saturation = _genSaturation.Value / 100.0;
        _generator.Contrast = _genContrast.Value / 100.0;
        _generator.Dark = ThemeEngine.IsDark(Colors.Background);
        UpdateGeneratorLabels();

        // The saturation track depends on the accent hue.
        _genSaturation.InvalidateVisual();

        var (background, text, accent) = ThemeEngine.Generate(_generator);
        Colors.Background = background;
        Colors.Text = text;
        Colors.Accent = accent;

        _syncing = true;
        try
        {
            _background.SetColor(background);
            _text.SetColor(text);
            _accent.SetColor(accent);
        }
        finally
        {
            _syncing = false;
        }

        MarkModified();
    }

    private void SyncFromColors()
    {
        _syncing = true;
        try
        {
            _background.SetColor(Colors.Background);
            _text.SetColor(Colors.Text);
            _accent.SetColor(Colors.Accent);
            foreach (var (group, row) in _syntaxRows)
            {
                row.SetColor(Colors.Syntax(group));
            }

            _syntaxNote.IsVisible = Colors.TokenColors is not null;
            _syntaxNote.Text = Colors.TokenColors is { } rules
                ? L.T("theme.vscodeRules", "Highlighting is taken from the VS Code theme as a whole ({0} rules). A group color recolors all its rules; the rest stays as in the original.", rules.Count)
                : "";
            _radius.Value = Colors.Radius;
            _gap.Value = Colors.Gap;
        }
        finally
        {
            _syncing = false;
        }

        _radiusValue.Text = $"{Colors.Radius:F0} px";
        _gapValue.Text = $"{Colors.Gap:F0} px";
        UpdateDensityButtons();
        UpdateName();
    }

    private void UpdateDensityButtons()
    {
        foreach (var button in _densityButtons)
        {
            button.Classes.Set("selected", button.Tag is int value && value == Colors.Density);
        }
    }

    private void MarkModified()
    {
        IsModified = true;
        UpdateName();
        ThemeChanged?.Invoke();
    }

    private void UpdateName()
    {
        _nameText.Text = IsModified ? L.T("theme.modified", "{0} · modified", Colors.Name) : Colors.Name;
        _saveRow.IsVisible = IsModified;
        _saveButton.IsVisible = IsModified && !ThemeStore.Library.IsReserved(Colors.Name) && ThemeStore.Library.Exists(Colors.Name);

        // A card is selected while the theme still matches its preset exactly.
        foreach (var card in _cards.Concat(_vsCodeCards))
        {
            card.IsSelected = !IsModified && card.Preset.Name == Colors.Name;
        }
    }

    private void UpdateGeneratorLabels()
    {
        _genHueValue.Text = $"{_genHue.Value:F0}°";
        _genAccentHueValue.Text = $"{_genAccentHue.Value:F0}°";
        _genSaturationValue.Text = $"{_genSaturation.Value:F0}%";
        _genContrastValue.Text = $"{_genContrast.Value:F0}%";
    }

    /// <summary>Miniatures: «Тёмная», «Светлая», then the saved ones (with a delete button on hover).</summary>
    private void RebuildGallery()
    {
        _gallery.Children.Clear();
        _cards.Clear();
        foreach (var theme in ThemePresets.All)
        {
            _gallery.Children.Add(GalleryItem(theme, deletable: false));
        }

        foreach (var theme in ThemeStore.LoadCustom())
        {
            _gallery.Children.Add(GalleryItem(theme, deletable: true));
        }
    }

    private Control GalleryItem(ThemeColors theme, bool deletable, List<ThemePreviewCard>? cards = null)
    {
        var card = new ThemePreviewCard(theme);
        card.Selected += ApplyPreset;
        (cards ?? _cards).Add(card);

        var cell = new Grid();
        cell.Children.Add(card);
        if (deletable)
        {
            var delete = new Button
            {
                Content = Atoll.Sdk.UI.Icons.View(Atoll.Sdk.UI.Icons.Close, 12),
                Classes = { "flat", "small" },
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0),
                Padding = new Thickness(6, 2),
                IsVisible = false,
            };
            ToolTip.SetTip(delete, L.T("theme.delete.tip", "Delete the theme “{0}”", theme.Name));
            delete.Click += (_, e) =>
            {
                e.Handled = true;
                _ = DeleteAsync(theme);
            };
            cell.Children.Add(delete);
            // The cross takes the corner where the selected theme's check mark is.
            cell.PointerEntered += (_, _) =>
            {
                delete.IsVisible = true;
                card.HideCheck = true;
            };
            cell.PointerExited += (_, _) =>
            {
                delete.IsVisible = false;
                card.HideCheck = false;
            };
        }

        var item = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 8, 10) };
        item.Children.Add(cell);
        item.Children.Add(new TextBlock
        {
            Text = theme.Name,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }.WithFontSize(UiFont.Medium));
        return item;
    }

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    /// <summary>Shows or hides the themes of an installed VS Code; the first time, finds and reads them in the background.</summary>
    private async Task ToggleVsCodeThemesAsync()
    {
        if (_vsCodeLoading)
        {
            return;
        }

        if (_vsCodeLoaded)
        {
            var show = !_vsCodeGallery.IsVisible;
            _vsCodeGallery.IsVisible = show;
            _vsCodeNote.IsVisible = show;
            _vsCodeToggle.Content = VsCodeToggleContent(show);
            return;
        }

        _vsCodeLoading = true;
        _vsCodeToggle.Content = L.T("theme.vscode.searching", "Themes from VS Code — searching…");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<ThemeColors> themes;
        int failed;
        try
        {
            (themes, failed) = await Task.Run(() =>
            {
                var found = new List<ThemeColors>();
                var broken = 0;
                foreach (var entry in VsCodeThemeCatalog.Find())
                {
                    // Someone else's files: whatever is wrong with one theme, the others still show.
                    try
                    {
                        var file = VsCodeTheme.Load(entry.Path).ToThemeFile(entry.Label, entry.IsLight);
                        file.Name = entry.Label; // the name VS Code shows, not the one inside the file
                        found.Add(ThemeStore.FromFile(file));
                    }
                    catch (Exception)
                    {
                        broken++;
                    }
                }

                return (found, broken);
            });
        }
        catch (Exception ex)
        {
            // Not even the list could be read: say so, and let the button try again later.
            _vsCodeLoading = false;
            _vsCodeToggle.Content = VsCodeToggleContent(open: false);
            _vsCodeNote.Text = L.T("theme.vscode.readFailed", "Could not read VS Code themes: {0}", ex.Message);
            _vsCodeNote.IsVisible = true;
            return;
        }

        _vsCodeLoading = false;
        _vsCodeLoaded = true;
        foreach (var theme in themes)
        {
            var item = GalleryItem(theme, deletable: false, _vsCodeCards);
            _vsCodeGallery.Children.Add(item);
        }

        _vsCodeNote.Text = themes.Count == 0
            ? L.T("theme.vscode.notFound", "VS Code or its themes were not found (looked in %USERPROFILE%\\.vscode\\extensions and in the VS Code install folder).")
            : L.T("theme.vscode.found", "Themes found: {0}{1} · {2} ms. ", themes.Count,
                  failed > 0 ? L.T("theme.vscode.unread", ", not read: {0}", failed) : "", clock.ElapsedMilliseconds) +
              L.T("theme.vscode.found.hint", "The chosen theme becomes the current one; to keep it among your own, click “Save as New…”.");
        _vsCodeGallery.IsVisible = true;
        _vsCodeNote.IsVisible = true;
        _vsCodeToggle.Content = VsCodeToggleContent(open: true);
        UpdateName();
    }

    /// <summary>Asks for a name and adds the current colors as a new miniature, which becomes the current theme.</summary>
    private async Task SaveAsNewAsync()
    {
        if (Owner is not { } owner)
        {
            return;
        }

        var library = ThemeStore.Library;
        var suggested = library.SuggestName(library.IsReserved(Colors.Name) ? L.T("theme.myTheme", "My theme") : Colors.Name);
        while (true)
        {
            var name = await new InputDialog(L.T("theme.new.title", "New Theme"), L.T("theme.new.name", "Name"), suggested, L.T("theme.new.save", "Save")).ShowDialog<string?>(owner);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            name = name.Trim();
            if (library.IsReserved(name))
            {
                await new MessageDialog(L.T("theme.nameTaken.title", "Name Taken"), L.T("theme.nameTaken.text", "“{0}” is a built-in theme. Choose another name.", name))
                    .ShowDialog(owner);
                suggested = library.SuggestName(name);
                continue;
            }

            if (library.Exists(name))
            {
                var answer = await new ConfirmDialog(L.T("theme.exists.title", "The Theme Exists"), L.T("theme.exists.text", "The theme “{0}” is already saved. Replace it with the current colors?", name), L.T("theme.exists.replace", "Replace"), null)
                    .ShowDialog<ConfirmResult>(owner);
                if (answer != ConfirmResult.Save)
                {
                    suggested = library.SuggestName(name);
                    continue;
                }
            }

            SaveToLibrary(name);
            return;
        }
    }

    private static readonly FilePickerFileType JsonFiles = new(L.T("theme.fileType", "Theme (JSON)")) { Patterns = ["*.json"] };

    /// <summary>Adds a theme from a file (ours or VS Code's) to the gallery and switches to it.</summary>
    private async Task ImportAsync()
    {
        if (Owner is not { } owner)
        {
            return;
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("theme.import.title", "Import Theme"),
            AllowMultiple = false,
            FileTypeFilter = [JsonFiles, FilePickerFileTypes.All],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        ThemeFile file;
        try
        {
            file = ThemeTransfer.Read(path);
        }
        catch (System.IO.InvalidDataException ex)
        {
            await new MessageDialog(L.T("theme.import.failed", "Could Not Import the Theme"), $"{System.IO.Path.GetFileName(path)}: {ex.Message}.")
                .ShowDialog(owner);
            return;
        }

        var library = ThemeStore.Library;
        file.Name = library.SuggestName(file.Name); // never replaces a theme silently
        try
        {
            library.Save(file);
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            _nameText.Text = L.T("theme.saveFailed", "Could not save the theme: {0}", ex.Message);
            return;
        }

        RebuildGallery();
        ApplyPreset(ThemeStore.FromFile(file));
    }

    private async Task ExportAsync()
    {
        if (Owner is not { } owner)
        {
            return;
        }

        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("theme.export.title", "Export Theme"),
            SuggestedFileName = SafeFileName(Colors.Name) + ".json",
            DefaultExtension = "json",
            FileTypeChoices = [JsonFiles],
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            ThemeTransfer.Write(ThemeStore.ToFile(Colors), path);
            _nameText.Text = L.T("theme.exported", "{0} — saved to {1}", Colors.Name, System.IO.Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _nameText.Text = L.T("theme.fileSaveFailed", "Could not save the file: {0}", ex.Message);
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return safe.Length > 0 ? safe : "theme";
    }

    /// <summary>Writes the current colors as the saved theme <paramref name="name"/>; it becomes the current, unchanged theme.</summary>
    private void SaveToLibrary(string name)
    {
        var saved = Colors.Clone();
        saved.Name = name;
        try
        {
            ThemeStore.Library.Save(ThemeStore.ToFile(saved));
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            _nameText.Text = L.T("theme.saveFailed", "Could not save the theme: {0}", ex.Message);
            return;
        }

        Colors = saved;
        IsModified = false;
        RebuildGallery();
        UpdateName();
        ThemeChanged?.Invoke();
    }

    private async Task DeleteAsync(ThemeColors theme)
    {
        if (Owner is not { } owner)
        {
            return;
        }

        var answer = await new ConfirmDialog(L.T("theme.delete.title", "Delete Theme"), L.T("theme.delete.text", "Delete the theme “{0}”? The built-in “Dark” and “Light” stay.", theme.Name), L.T("theme.delete.button", "Delete"), null)
            .ShowDialog<ConfirmResult>(owner);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        try
        {
            ThemeStore.Library.Delete(theme.Name);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _nameText.Text = L.T("theme.deleteFailed", "Could not delete the theme: {0}", ex.Message);
            return;
        }

        RebuildGallery();
        if (string.Equals(Colors.Name, theme.Name, StringComparison.OrdinalIgnoreCase))
        {
            // The current theme is gone: back to the built-in one of the same kind.
            ApplyPreset(ThemeEngine.IsDark(Colors.Background) ? ThemePresets.Dark : ThemePresets.Light);
        }
        else
        {
            UpdateName();
        }
    }

    private ColorEditorRow AddColorRow(Panel parent, string label, Action<Color> set)
    {
        var row = new ColorEditorRow(label);
        row.ColorChanged += c =>
        {
            if (_syncing) return;
            set(c);
            MarkModified();
        };
        parent.Children.Add(row);
        return row;
    }

    private void AddDerivedSwatch(string name, Color color)
    {
        var swatch = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80)),
            Background = new SolidColorBrush(color)
        };
        ToolTip.SetTip(swatch, $"{name}: {ColorHex.ToHex(color)}");
        _derived.Children.Add(swatch);
    }

    private IdeSlider AddSlider(
        Panel parent, string name, double min, double max, out TextBlock value,
        Func<IBrush>? trackBrush = null, Func<double, Color>? thumbColor = null)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        header.Children.Add(new TextBlock { Text = name });
        value = new TextBlock { Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(value, 1);
        header.Children.Add(value);

        var slider = new IdeSlider
        {
            Minimum = min,
            Maximum = max,
            TrackBrush = trackBrush,
            ThumbColor = thumbColor
        };
        _sliders.Add(slider);

        parent.Children.Add(header);
        parent.Children.Add(slider);
        return slider;
    }

    /// <summary>A header row that shows or hides its content, styled like the rest of the panel.</summary>
    private static Control CollapsibleSection(string title, Control content)
    {
        var chevron = new Path
        {
            Classes = { "chevron" },
            Data = Geometry.Parse("M 0,0 L 4,4 L 8,0"),
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new RotateTransform(-90)
        };

        var headerContent = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        headerContent.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(chevron, 1);
        headerContent.Children.Add(chevron);

        var header = new Border
        {
            Classes = { "surface", "sectionHeader" },
            Padding = new Thickness(10, 8),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = headerContent
        };

        content.IsVisible = false;
        content.Margin = new Thickness(2, 8, 2, 0);

        header.PointerPressed += (_, e) =>
        {
            content.IsVisible = !content.IsVisible;
            chevron.RenderTransform = new RotateTransform(content.IsVisible ? 0 : -90);
            e.Handled = true;
        };

        var section = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        section.Children.Add(header);
        section.Children.Add(content);
        return section;
    }

    private static IBrush HueGradient(double saturation, double value)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative)
        };
        for (var i = 0; i <= 6; i++)
        {
            brush.GradientStops.Add(new GradientStop(Hsv.ToColor(i * 60, saturation, value), i / 6.0));
        }
        return brush;
    }

    private static IBrush TwoColorGradient(Color from, Color to) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops = { new GradientStop(from, 0), new GradientStop(to, 1) }
    };

    private static TextBlock Header(string text, double top = 0) => new()
    {
        Text = text,
        Classes = { "header" },
        Margin = new Thickness(0, top, 0, 6)
    };

    /// <summary>"Themes from VS Code" with a chevron that turns down when the list is open.</summary>
    private static Control VsCodeToggleContent(bool open)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Atoll.Sdk.UI.Icons.Folding(open));
        row.Children.Add(new TextBlock { Text = L.T("theme.vscode", "Themes from VS Code"), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
