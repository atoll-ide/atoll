using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Atoll.App.Theme;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>
/// Picker shown in the flyout: color wheel, brightness bar, old/new preview and HEX.
/// Keeps its own HSV state so the hue is not lost when the color becomes gray or black.
/// </summary>
public sealed class ColorPickerPanel : StackPanel
{
    private readonly ColorWheel _wheel = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ValueBar _valueBar = new();
    private readonly Border _oldSwatch;
    private readonly Border _newSwatch;
    private readonly TextBox _hex;

    private double _hue;
    private double _saturation;
    private double _value = 1;
    private Color _oldColor;
    private bool _suppress;

    /// <summary>Raised for every user change.</summary>
    public event Action<Color>? ColorChanged;

    public Color Color { get; private set; }

    public ColorPickerPanel(string title)
    {
        Width = 236;
        Spacing = 10;

        Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
        Children.Add(_wheel);

        var valueHeader = new TextBlock { Text = L.T("colorPicker.brightness", "Brightness"), Opacity = 0.75, Margin = new Thickness(0, 2, 0, -6) }.WithFontSize(UiFont.Medium);
        Children.Add(valueHeader);
        Children.Add(_valueBar);

        _oldSwatch = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80)),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
        };
        ToolTip.SetTip(_oldSwatch, L.T("colorPicker.old.tip", "Before. Click to go back to it."));
        _oldSwatch.PointerPressed += (_, e) =>
        {
            SetFromColor(_oldColor);
            Raise();
            e.Handled = true;
        };

        // The final color, including brightness. Bigger than "old" so it is the main thing to look at.
        _newSwatch = new Border
        {
            Width = 64,
            Height = 40,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80))
        };
        ToolTip.SetTip(_newSwatch, L.T("colorPicker.new.tip", "The resulting color with brightness applied"));

        _hex = new TextBox
        {
            FontFamily = new FontFamily("Cascadia Code,Consolas,Courier New"),
            MaxLength = 7,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Bottom
        }.WithFontSize(UiFont.Medium);

        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        bottom.Children.Add(Labeled(L.T("colorPicker.before", "before"), _oldSwatch));
        var newLabeled = Labeled(L.T("colorPicker.after", "after"), _newSwatch);
        newLabeled.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(newLabeled, 1);
        bottom.Children.Add(newLabeled);
        Grid.SetColumn(_hex, 2);
        bottom.Children.Add(_hex);
        Children.Add(bottom);

        _wheel.Changed += () =>
        {
            _hue = _wheel.Hue;
            _saturation = _wheel.Saturation;
            UpdateFromHsv(updateWheel: false, updateBar: true);
        };
        _valueBar.Changed += () =>
        {
            _value = _valueBar.Value;
            UpdateFromHsv(updateWheel: true, updateBar: false);
        };
        _hex.TextChanged += (_, _) =>
        {
            if (_suppress || !ColorHex.TryParse(_hex.Text, out var parsed))
            {
                return;
            }

            SetFromColor(parsed, updateHex: false);
            Raise();
        };
    }

    /// <summary>Called when the flyout opens: remembers the color as "old".</summary>
    public void Begin(Color color)
    {
        _oldColor = color;
        _oldSwatch.Background = new SolidColorBrush(color);
        SetFromColor(color);
    }

    private void SetFromColor(Color color, bool updateHex = true)
    {
        var (h, s, v) = Hsv.FromColor(color);

        // Keep the previous hue for grays, and the previous hue and saturation for black.
        if (v > 0)
        {
            if (s > 0)
            {
                _hue = h;
            }
            _saturation = s;
        }
        _value = v;

        Color = color;
        _wheel.SetHsv(_hue, _saturation, _value);
        _valueBar.SetHsv(_hue, _saturation, _value);
        _newSwatch.Background = new SolidColorBrush(color);

        if (updateHex)
        {
            SetHexText(color);
        }
    }

    private void UpdateFromHsv(bool updateWheel, bool updateBar)
    {
        Color = Hsv.ToColor(_hue, _saturation, _value);
        if (updateWheel)
        {
            _wheel.SetHsv(_hue, _saturation, _value);
        }
        if (updateBar)
        {
            _valueBar.SetHsv(_hue, _saturation, _value);
        }

        _newSwatch.Background = new SolidColorBrush(Color);
        SetHexText(Color);
        Raise();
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

    private void Raise() => ColorChanged?.Invoke(Color);

    private static StackPanel Labeled(string caption, Control content)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(new TextBlock { Text = caption, Opacity = 0.7 }.WithFontSize(UiFont.Small));
        panel.Children.Add(content);
        return panel;
    }
}
