using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace MarkdownPreview.Views;

/// <summary>
/// Pictures of the preview: local files only (nothing is downloaded), read in the background and
/// kept while the file is unchanged, so typing does not reload them.
/// </summary>
internal sealed class ImageCache
{
    private const int MaxPixelWidth = 2400;
    private const int MaxEntries = 64;

    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico",
    };

    private readonly Dictionary<string, (DateTime Written, Task<Bitmap?> Bitmap)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsRemote(string source) =>
        source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("//", StringComparison.Ordinal) ||
        source.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

    /// <summary>The local file of an image the preview can show, or null (an address, SVG, a missing file).</summary>
    public string? Resolve(string source, string? baseFolder)
    {
        if (string.IsNullOrWhiteSpace(source) || IsRemote(source))
        {
            return null;
        }

        var path = Core.LinkTarget.LocalFile(source, baseFolder);
        return path is not null && Supported.Contains(Path.GetExtension(path)) && File.Exists(path) ? path : null;
    }

    /// <summary>Calls <paramref name="loaded"/> on the UI thread when the picture is read (right away if it is cached).</summary>
    public void Load(string path, Action<Bitmap> loaded)
    {
        DateTime written;
        try
        {
            written = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception)
        {
            return;
        }

        if (!_cache.TryGetValue(path, out var entry) || entry.Written != written)
        {
            if (_cache.Count >= MaxEntries)
            {
                _cache.Clear();
            }

            entry = (written, Task.Run(() => Read(path)));
            _cache[path] = entry;
        }

        if (entry.Bitmap.IsCompletedSuccessfully)
        {
            if (entry.Bitmap.Result is { } ready)
            {
                loaded(ready);
            }

            return;
        }

        entry.Bitmap.ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } bitmap)
            {
                Dispatcher.UIThread.Post(() => loaded(bitmap));
            }
        }, TaskScheduler.Default);
    }

    private static Bitmap? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = new Bitmap(stream);
            if (bitmap.PixelSize.Width <= MaxPixelWidth)
            {
                return bitmap;
            }

            // Very large photos: keep a smaller copy in memory.
            bitmap.Dispose();
            stream.Position = 0;
            return Bitmap.DecodeToWidth(stream, MaxPixelWidth);
        }
        catch (Exception)
        {
            return null; // not a picture Avalonia can read
        }
    }
}
