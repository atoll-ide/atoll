using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Atoll.Core.Localization;

namespace Atoll.App.UI;

/// <summary>
/// A picture in a tab instead of its bytes as text: fitted to the tab (never enlarged), a click switches to 100 %.
/// Decoded in the background, so a large photo does not freeze the window. SVG stays text: it is XML people edit.
/// </summary>
public sealed class ImageView : DockPanel
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico"];

    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    private readonly TextBlock _info = new() { Margin = new Thickness(14, 8) };
    private bool _actualSize;

    public static bool IsImage(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public ImageView(string path)
    {
        _info.Classes.Add("caption");
        _info.Text = L.T("image.loading", "Loading…");
        DockPanel.SetDock(_info, Dock.Top);
        Children.Add(_info);

        _image.HorizontalAlignment = HorizontalAlignment.Center;
        _image.VerticalAlignment = VerticalAlignment.Center;
        _image.Margin = new Thickness(16);
        _scroll.Content = _image;
        Children.Add(_scroll);
        _image.PointerPressed += (_, _) => Toggle();
        ToolTip.SetTip(_image, L.T("image.toggle.tip", "Click: fit to the tab / actual size"));

        _ = LoadAsync(path);
    }

    private void Toggle()
    {
        _actualSize = !_actualSize;
        _image.Stretch = _actualSize ? Stretch.None : Stretch.Uniform;
    }

    private async Task LoadAsync(string path)
    {
        try
        {
            var (bitmap, bytes) = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return (new Bitmap(stream), new FileInfo(path).Length);
            });
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _image.Source = bitmap;
                var size = bytes < 1 << 20 ? L.T("size.kb", "{0} KB", Math.Max(1, bytes / 1024)) : L.T("size.mb", "{0:N1} MB", bytes / 1024.0 / 1024.0);
                _info.Text = L.T("image.info", "{0} × {1} px · {2} · {3}", bitmap.PixelSize.Width, bitmap.PixelSize.Height, size,
                    Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _info.Text = L.T("image.failed", "The picture could not be shown: {0}", e.Message));
        }
    }
}
