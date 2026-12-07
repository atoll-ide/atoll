using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Atoll.Core.Files;
using Atoll.Core.Search;
using Xunit;

namespace Atoll.Core.Tests;

public class TextSearchTests
{
    private const string Code = "var count = 1;\r\nCount++;\r\nvar counter = count + 1; // count\n";

    private static List<SearchMatch> Find(string query, bool matchCase = false, bool wholeWord = false, bool regex = false) =>
        TextSearch.FindInText("a.cs", Code, TextSearch.BuildRegex(new SearchOptions(query, matchCase, wholeWord, regex)));

    [Fact]
    public void Find_IgnoresCase_ByDefault()
    {
        Assert.Equal(5, Find("count").Count);
    }

    [Fact]
    public void Find_MatchCase()
    {
        var matches = Find("Count", matchCase: true);
        Assert.Single(matches);
        Assert.Equal(2, matches[0].Line);
        Assert.Equal(1, matches[0].Column);
    }

    [Fact]
    public void Find_WholeWord_SkipsCounter()
    {
        var matches = Find("count", wholeWord: true);
        Assert.Equal(4, matches.Count);
        Assert.DoesNotContain(matches, m => m.LineText.Substring(m.Column - 1, m.Length) == "counter");
    }

    [Fact]
    public void Find_ReportsLineColumnAndLineText_WithMixedLineEndings()
    {
        var last = Find("// count").Single();
        Assert.Equal(3, last.Line);
        Assert.Equal(26, last.Column);
        Assert.Equal("var counter = count + 1; // count", last.LineText);
    }

    [Fact]
    public void Find_Regex()
    {
        var matches = Find(@"\d+", regex: true);
        Assert.Equal(2, matches.Count);
    }

    [Fact]
    public void Find_SpecialCharacters_AreLiteral_WithoutRegex()
    {
        Assert.Single(Find("count++"));
    }

    [Fact]
    public void InvalidRegex_Throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => TextSearch.BuildRegex(new SearchOptions("(", UseRegex: true)));
    }

    [Fact]
    public void Replace_Literal_DoesNotInterpretDollar()
    {
        var (text, count) = TextSearch.ReplaceInText("a b a", new SearchOptions("a"), "$1");
        Assert.Equal("$1 b $1", text);
        Assert.Equal(2, count);
    }

    [Fact]
    public void Replace_Regex_UsesGroups()
    {
        var (text, count) = TextSearch.ReplaceInText("get_name get_age", new SearchOptions(@"get_(\w+)", UseRegex: true), "Get$1");
        Assert.Equal("Getname Getage", text);
        Assert.Equal(2, count);
    }

    [Fact]
    public void LooksBinary_DetectsZeroBytes_ButNotUtf16()
    {
        Assert.True(TextSearch.LooksBinary(new byte[] { 0x4D, 0x5A, 0x00, 0x01 }));
        Assert.False(TextSearch.LooksBinary(Encoding.UTF8.GetBytes("plain text")));
        var utf16 = new UnicodeEncoding(false, true);
        Assert.False(TextSearch.LooksBinary(utf16.GetPreamble().Concat(utf16.GetBytes("text")).ToArray()));
    }

    [Fact]
    public void FindInFiles_UsesOpenText_SkipsBinary_AndReplaceKeepsEncoding()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ide-search-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var cp1251 = Path.Combine(dir, "old.php");
            var open = Path.Combine(dir, "open.cs");
            var binary = Path.Combine(dir, "image.bin");
            File.WriteAllBytes(cp1251, Encoding.GetEncoding(1251).GetBytes("echo 'Привет';\r\n"));
            File.WriteAllText(open, "on disk: nothing");
            File.WriteAllBytes(binary, new byte[] { 0x50, 0x00, 0x72, 0x00 });

            var options = new SearchOptions("Привет");
            var openTexts = new Dictionary<string, string> { [open] = "unsaved: Привет" };
            var summary = TextSearch.FindInFiles(new[] { cp1251, open, binary }, options, openTexts);

            Assert.Equal(2, summary.Matches.Count);
            Assert.Equal(2, summary.FilesWithMatches);
            Assert.Equal(2, summary.FilesSearched); // the binary file is skipped

            Assert.Equal(1, TextSearch.ReplaceInFile(cp1251, options, "Пока"));
            var saved = TextFile.Read(cp1251);
            Assert.Equal("echo 'Пока';\r\n", saved.Text);
            Assert.Equal("Windows-1251", saved.Format.EncodingLabel);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
