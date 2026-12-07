using System;
using System.IO;
using System.Linq;
using System.Text;
using Atoll.Core.Files;
using Xunit;

namespace Atoll.Core.Tests;

public class TextFileTests
{
    static TextFileTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Fact]
    public void Utf8WithoutBom_IsDetected()
    {
        var content = TextFile.Decode(new UTF8Encoding(false).GetBytes("Привет\nмир"));

        Assert.Equal("Привет\nмир", content.Text);
        Assert.False(content.Format.HasBom);
        Assert.Equal("UTF-8", content.Format.EncodingLabel);
        Assert.Equal(LineEnding.Lf, content.Format.LineEnding);
    }

    [Fact]
    public void Utf8WithBom_IsDetectedAndBomIsNotInText()
    {
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("abc")).ToArray();
        var content = TextFile.Decode(bytes);

        Assert.Equal("abc", content.Text);
        Assert.True(content.Format.HasBom);
        Assert.Equal("UTF-8 BOM", content.Format.EncodingLabel);
    }

    [Fact]
    public void Utf16LittleEndian_IsDetectedByBom()
    {
        var encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes("тест")).ToArray();
        var content = TextFile.Decode(bytes);

        Assert.Equal("тест", content.Text);
        Assert.Equal("UTF-16 LE", content.Format.EncodingLabel);
    }

    [Fact]
    public void InvalidUtf8_FallsBackToWindows1251()
    {
        var bytes = Encoding.GetEncoding(1251).GetBytes("Привет, мир");
        var content = TextFile.Decode(bytes);

        Assert.Equal("Привет, мир", content.Text);
        Assert.Equal("Windows-1251", content.Format.EncodingLabel);
    }

    [Theory]
    [InlineData("a\r\nb\r\n", LineEnding.CrLf)]
    [InlineData("a\nb\n", LineEnding.Lf)]
    [InlineData("a\rb", LineEnding.Cr)]
    [InlineData("a\r\nb\nc", LineEnding.Mixed)]
    [InlineData("one line", LineEnding.None)]
    [InlineData("", LineEnding.None)]
    public void LineEndings_AreDetected(string text, LineEnding expected)
    {
        Assert.Equal(expected, TextFile.DetectLineEnding(text));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Save_KeepsEncodingBomAndLineEndings(bool withBom)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ide-test-{Guid.NewGuid():N}.txt");
        try
        {
            var original = withBom
                ? new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("строка 1\r\nстрока 2\r\n")).ToArray()
                : Encoding.UTF8.GetBytes("строка 1\r\nстрока 2\r\n");
            File.WriteAllBytes(path, original);

            var content = TextFile.Read(path);
            TextFile.Save(path, content.Text, content.Format);

            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.False(File.Exists(path + ".ide-saving"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_Windows1251_RoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ide-test-{Guid.NewGuid():N}.txt");
        try
        {
            var original = Encoding.GetEncoding(1251).GetBytes("<?php echo 'Привет'; ?>\r\n");
            File.WriteAllBytes(path, original);

            var content = TextFile.Read(path);
            TextFile.Save(path, content.Text + "// ok\r\n", content.Format);

            var saved = Encoding.GetEncoding(1251).GetString(File.ReadAllBytes(path));
            Assert.Equal("<?php echo 'Привет'; ?>\r\n// ok\r\n", saved);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
