using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Atoll.Core.Localization;
using Atoll.Core.Plugins;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>Loads and decodes screenshots; the small ones shown last are kept, so rebuilding a page does not blink.</summary>
public sealed class ScreenshotLoader(PluginScreenshots source)
{
    private const int KeptThumbnails = 12;
    private readonly List<(string Sha256, Bitmap Picture)> _thumbnails = new();

    public Bitmap? Thumbnail(CatalogScreenshot screenshot) => _thumbnails.FirstOrDefault(t => t.Sha256 == screenshot.Sha256).Picture;

    /// <summary>Null when there is no picture to show (see <see cref="PluginScreenshots"/>).</summary>
    public async Task<Bitmap?> ThumbnailAsync(CatalogScreenshot screenshot, int height, CancellationToken cancellationToken)
    {
        if (await DecodeAsync(screenshot, stream => Bitmap.DecodeToHeight(stream, height), cancellationToken) is not { } picture)
        {
            return null;
        }

        _thumbnails.RemoveAll(t => t.Sha256 == screenshot.Sha256);
        _thumbnails.Add((screenshot.Sha256, picture));
        if (_thumbnails.Count > KeptThumbnails)
        {
            _thumbnails.RemoveAt(0); // not disposed: it can still be on the screen
        }

        return picture;
    }

    public Task<Bitmap?> FullAsync(CatalogScreenshot screenshot, CancellationToken cancellationToken) =>
        DecodeAsync(screenshot, stream => new Bitmap(stream), cancellationToken);

    private async Task<Bitmap?> DecodeAsync(CatalogScreenshot screenshot, Func<Stream, Bitmap> decode, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(async () =>
            {
                if (await source.GetAsync(screenshot, cancellationToken) is not { } bytes)
                {
                    return null;
                }

                using var stream = new MemoryStream(bytes);
                return decode(stream);
            }, cancellationToken);
        }
        catch (Exception)
        {
            return null; // left the page, or a file that only looks like a picture
        }
    }
}

/// <summary>A plugin's screenshots in a row, small; a click opens them large. Hidden when none can be shown.</summary>
public sealed class ScreenshotStrip : UserControl
{
    private const double ThumbnailHeight = 168;

    /// <summary>The arrow keys run through the list of plugins: nothing is fetched for those only passed by.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(250);

    private readonly CancellationTokenSource _left = new();
    private bool _started;

    public ScreenshotStrip(IReadOnlyList<CatalogScreenshot> screenshots, ScreenshotLoader loader, Action<int> open)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 10) };
        var buttons = new List<Button>();
        for (var i = 0; i < screenshots.Count; i++)
        {
            var index = i;
            var button = new Button
            {
                Classes = { "screenshot" },
                Height = ThumbnailHeight,
                MinWidth = 60,
                Width = loader.Thumbnail(screenshots[i]) is null ? ThumbnailHeight * 1.6 : double.NaN, // a place for the picture until it comes
                Content = Picture(loader.Thumbnail(screenshots[i])),
                Tag = "screenshot:" + i,
            };
            AutomationProperties.SetName(button, L.T("screenshots.name", "Screenshot: {0}", screenshots[i].Caption));
            ToolTip.SetTip(button, screenshots[i].Caption);
            button.Click += (_, _) => open(index);
            buttons.Add(button);
            row.Children.Add(button);
        }

        Content = new ScrollViewer
        {
            Content = row,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        AttachedToVisualTree += (_, _) =>
        {
            if (!_started)
            {
                _started = true;
                _ = LoadAsync(screenshots, loader, buttons);
            }
        };
        DetachedFromVisualTree += (_, _) => _left.Cancel();
    }

    private async Task LoadAsync(IReadOnlyList<CatalogScreenshot> screenshots, ScreenshotLoader loader, List<Button> buttons)
    {
        var missing = Enumerable.Range(0, screenshots.Count).Where(i => loader.Thumbnail(screenshots[i]) is null).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        try
        {
            await Task.Delay(Delay, _left.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        await Task.WhenAll(missing.Select(async i =>
        {
            var picture = await loader.ThumbnailAsync(screenshots[i], (int)Math.Ceiling(ThumbnailHeight * scale), _left.Token);
            buttons[i].IsVisible = picture is not null;
            buttons[i].Width = double.NaN;
            buttons[i].Content = Picture(picture);
        }));
        IsVisible = buttons.Any(b => b.IsVisible);
    }

    private static Image Picture(Bitmap? picture)
    {
        var image = new Image { Source = picture, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }
}

/// <summary>A plugin's screenshots, large, in a tab: one at a time, the arrows go through them.</summary>
public sealed class ScreenshotsView : UserControl
{
    private readonly IReadOnlyList<CatalogScreenshot> _screenshots;
    private readonly ScreenshotLoader _loader;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(16, 4) };
    private readonly TextBlock _caption = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _previous = Arrow(Icons.Back, L.T("screenshots.previous", "Previous"), "previous");
    private readonly Button _next = Arrow(Icons.Forward, L.T("screenshots.next", "Next"), "next");
    private int _index;

    public ScreenshotsView(IReadOnlyList<CatalogScreenshot> screenshots, int index, ScreenshotLoader loader)
    {
        _screenshots = screenshots;
        _loader = loader;
        _previous.Click += (_, _) => Show(_index - 1);
        _next.Click += (_, _) => Show(_index + 1);
        _previous.IsVisible = _next.IsVisible = screenshots.Count > 1;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(14, 8) };
        bar.Children.Add(_previous);
        bar.Children.Add(_next);
        bar.Children.Add(_caption);
        var layout = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar);
        layout.Children.Add(_image);
        Content = layout;

        Focusable = true;
        AttachedToVisualTree += (_, _) => Focus();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Show(index);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Show(_index + (e.Key == Key.Left ? -1 : 1));
        }
    }

    /// <summary>Another one, or another plugin's in the same tab.</summary>
    private void Show(int index)
    {
        if (index < 0 || index >= _screenshots.Count)
        {
            return;
        }

        _index = index;
        var screenshot = _screenshots[index];
        _previous.IsEnabled = index > 0;
        _next.IsEnabled = index < _screenshots.Count - 1;
        _caption.Text = _screenshots.Count > 1 ? $"{index + 1} / {_screenshots.Count} · {screenshot.Caption}" : screenshot.Caption;
        AutomationProperties.SetName(_image, screenshot.Caption);
        _ = LoadAsync(index);
    }

    private async Task LoadAsync(int index)
    {
        var picture = await _loader.FullAsync(_screenshots[index], CancellationToken.None);
        if (index == _index)
        {
            _image.Source = picture; // the previous one stays until this one is ready
        }
    }

    private static Button Arrow(string icon, string name, string tag)
    {
        var button = new Button { Content = Icons.View(icon, 14), Classes = { "flat", "small" }, Tag = tag };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }
}
