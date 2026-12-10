using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Theme;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// One color setting: label, HEX field and a swatch. Clicking the swatch opens
/// a color wheel with a brightness bar (<see cref="ColorPickerPanel"/>).
/// </summary>
public sealed class ColorEditorRow : Grid
{
    private readonly TextBox _hex;
    private readonly Border _fill;
    private readonly ColorPickerPanel _picker;

    private Color _color;
    private bool _suppress;

    /// <summary>Raised only for user edits, not for <see cref="SetColor"/>.</summary>
    public event Action<Color>? ColorChanged;

    public Color Color => _color;

    public ColorEditorRow(string label)
    {
        ColumnDefinitions = new ColumnDefinitions("*,86,Auto");
        Margin = new Thickness(0, 3, 0, 3);

        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _hex = new TextBox
        {
            FontFamily = new FontFamily("Cascadia Code,Consolas,Courier New"),
            MaxLength = 7,
            Margin = new Thickness(6, 0, 6, 0)
        }.WithFontSize(UiFont.Medium);
        SetColumn(_hex, 1);

        _fill = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80))
        };

        _picker = new ColorPickerPanel(label);
        var flyout = new Flyout { Content = _picker };
        flyout.Opened += (_, _) => _picker.Begin(_color);

        var swatch = new Button
        {
            Content = _fill,
            Padding = new Thickness(3),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = flyout
        };
        SetColumn(swatch, 2);

        Children.Add(text);
        Children.Add(_hex);
        Children.Add(swatch);

        _hex.TextChanged += (_, _) => OnHexChanged();
        _picker.ColorChanged += OnPickerChanged;
    }

    /// <summary>Shows a color without raising <see cref="ColorChanged"/>.</summary>
    public void SetColor(Color color)
    {
        _color = color;
        SetHexText(color);
        UpdateFill();
    }

    private void OnHexChanged()
    {
        // The text box may report a change after SetColor has already finished (and the same color
        // then is not a change made by the user): only a different color counts.
        if (_suppress || !ColorHex.TryParse(_hex.Text, out var color) || color == _color)
        {
            return;
        }

        _color = color;
        UpdateFill();
        ColorChanged?.Invoke(color);
    }

    private void OnPickerChanged(Color color)
    {
        _color = color;
        SetHexText(color);
        UpdateFill();
        ColorChanged?.Invoke(color);
    }

    private void SetHexText(Color color)
    {
        _suppress = true;
        try
        {
            _hex.Text = ColorHex.ToHex(color);
        }
        finally
        {
            _suppress = false;
        }
    }

    private void UpdateFill() => _fill.Background = new SolidColorBrush(_color);
}
