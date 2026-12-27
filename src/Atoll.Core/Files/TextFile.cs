using System;
using System.IO;
using System.Text;
using Atoll.Core.Localization;

namespace Atoll.Core.Files;

[PluginApi]
public enum LineEnding
{
    None,
    CrLf,
    Lf,
    Cr,
    Mixed
}

/// <summary>How a text file is stored on disk, so it can be saved back the same way.</summary>
[PluginApi]
public sealed record TextFileFormat(Encoding Encoding, bool HasBom, LineEnding LineEnding)
{
    public string EncodingLabel => Encoding switch
    {
        UTF8Encoding => HasBom ? "UTF-8 BOM" : "UTF-8",
        UnicodeEncoding u when u.CodePage == 1201 => "UTF-16 BE",
        UnicodeEncoding => "UTF-16 LE",
        _ when Encoding.CodePage == 1251 => "Windows-1251",
        _ => Encoding.WebName.ToUpperInvariant()
    };

    public string LineEndingLabel => LineEnding switch
    {
        LineEnding.CrLf => "CRLF",
        LineEnding.Lf => "LF",
        LineEnding.Cr => "CR",
        LineEnding.Mixed => L.T("lineEnding.mixed", "Mixed"),
        _ => "—"
    };
}

[PluginApi]
public sealed record TextFileContent(string Text, TextFileFormat Format);

/// <summary>Reads text files detecting encoding and line endings, and saves them back unchanged in format.</summary>
[PluginApi]
public static class TextFile
{
    private static readonly Encoding Utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    static TextFile()
    {
        // Makes Windows-1251 and other legacy code pages available on .NET.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static TextFileContent Read(string path) => Decode(File.ReadAllBytes(path));

    public static TextFileContent Decode(byte[] bytes)
    {
        Encoding encoding;
        bool hasBom;
        string text;

        if (StartsWith(bytes, 0xEF, 0xBB, 0xBF))
        {
            encoding = Utf8WithBom;
            hasBom = true;
            text = Utf8NoBom.GetString(bytes, 3, bytes.Length - 3);
        }
        else if (StartsWith(bytes, 0xFF, 0xFE))
        {
            encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
            hasBom = true;
            text = encoding.GetString(bytes, 2, bytes.Length - 2);
        }
        else if (StartsWith(bytes, 0xFE, 0xFF))
        {
            encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
            hasBom = true;
            text = encoding.GetString(bytes, 2, bytes.Length - 2);
        }
        else
        {
            hasBom = false;
            try
            {
                text = Utf8Strict.GetString(bytes);
                encoding = Utf8NoBom;
            }
            catch (DecoderFallbackException)
            {
                // Not valid UTF-8: most likely a legacy Russian Windows file.
                encoding = Encoding.GetEncoding(1251);
                text = encoding.GetString(bytes);
            }
        }

        return new TextFileContent(text, new TextFileFormat(encoding, hasBom, DetectLineEnding(text)));
    }

    public static LineEnding DetectLineEnding(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf++;
                    i++;
                }
                else
                {
                    cr++;
                }
            }
            else if (c == '\n')
            {
                lf++;
            }
        }

        var kinds = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        return kinds switch
        {
            0 => LineEnding.None,
            > 1 => LineEnding.Mixed,
            _ => crlf > 0 ? LineEnding.CrLf : lf > 0 ? LineEnding.Lf : LineEnding.Cr
        };
    }

    /// <summary>
    /// Saves text in the given format. Writes to a temporary file first and then replaces
    /// the original, so a crash during saving never leaves a half-written file.
    /// </summary>
    public static void Save(string path, string text, TextFileFormat format) => Save(path, Encode(text, format));

    /// <summary>The bytes of a text in the given format, as <see cref="Save(string, string, TextFileFormat)"/> writes them.</summary>
    public static byte[] Encode(string text, TextFileFormat format)
    {
        var preamble = format.HasBom ? format.Encoding.GetPreamble() : [];
        var bytes = new byte[preamble.Length + format.Encoding.GetByteCount(text)];
        preamble.CopyTo(bytes, 0);
        format.Encoding.GetBytes(text, bytes.AsSpan(preamble.Length));
        return bytes;
    }

    /// <summary>Replaces a file as a whole: a crash leaves the old one or the new one.</summary>
    public static void Save(string path, byte[] bytes)
    {
        var temp = path + ".ide-saving";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }

    private static bool StartsWith(byte[] bytes, params byte[] prefix)
    {
        if (bytes.Length < prefix.Length)
        {
            return false;
        }

        for (var i = 0; i < prefix.Length; i++)
        {
            if (bytes[i] != prefix[i])
            {
                return false;
            }
        }

        return true;
    }
}
