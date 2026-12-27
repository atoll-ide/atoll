using System;
using System.IO;
using System.Linq;
using System.Text;
using Atoll.Core.Editing;
using Atoll.Core.Files;
using Xunit;

namespace Atoll.Core.Tests;

public sealed class EditorConfigTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("atoll-editorconfig").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string path, string text)
    {
        var full = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    [Theory]
    // * stays in a folder, ** does not; without a slash the name counts in any folder
    [InlineData("*", "a/b/c.txt", true)]
    [InlineData("*.cs", "Program.cs", true)]
    [InlineData("*.cs", "src/deep/Program.cs", true)]
    [InlineData("*.cs", "Program.css", false)]
    [InlineData("src/*.cs", "src/Program.cs", true)]
    [InlineData("src/*.cs", "src/deep/Program.cs", false)]
    [InlineData("src/*.cs", "other/src/Program.cs", false)]
    [InlineData("/*.cs", "Program.cs", true)]
    [InlineData("/*.cs", "src/Program.cs", false)]
    [InlineData("src/**.cs", "src/deep/Program.cs", true)]
    [InlineData("samples/**", "samples/a/b.txt", true)]
    [InlineData("a/**/z.c", "a/z.c", true)]
    [InlineData("a/**/z.c", "a/b/c/z.c", true)]
    [InlineData("a/**/z.c", "a/bz.c", false)]
    [InlineData("src/", "src/a.cs", false)]
    [InlineData("?.txt", "a.txt", true)]
    [InlineData("?.txt", "ab.txt", false)]
    [InlineData("Makefile", "sub/Makefile", true)]
    [InlineData("a.b", "aXb", false)]
    [InlineData("a+(b)|^$.txt", "a+(b)|^$.txt", true)]
    // sets
    [InlineData("[ab].c", "b.c", true)]
    [InlineData("[ab].c", "c.c", false)]
    [InlineData("[!ab].c", "c.c", true)]
    [InlineData("[!ab].c", "a.c", false)]
    [InlineData("[ab*c].c", "*.c", true)]
    [InlineData("[ab.c", "[ab.c", true)]
    [InlineData("[^]a].c", "^.c", false)]
    // alternatives
    [InlineData("*.{js,ts}", "a.ts", true)]
    [InlineData("*.{js,ts}", "a.tsx", false)]
    [InlineData("{package.json,*.{yml,yaml}}", "x/ci.yaml", true)]
    [InlineData("{package.json,*.{yml,yaml}}", "package.json", true)]
    [InlineData("a{,b}.c", "a.c", true)]
    [InlineData("{single}.b", "{single}.b", true)]
    [InlineData("{single}.b", "single.b", false)]
    [InlineData("{.f", "{.f", true)]
    [InlineData("a,b", "a,b", true)]
    // numbers
    [InlineData("v{1..12}.txt", "v7.txt", true)]
    [InlineData("v{1..12}.txt", "v13.txt", false)]
    [InlineData("v{1..12}.txt", "v07.txt", false)]
    [InlineData("v{-3..3}.txt", "v-2.txt", true)]
    [InlineData("v{3..1}.txt", "v2.txt", false)]
    [InlineData("v{1..12}.txt", "v99999999999999999999.txt", false)]
    // a backslash makes the next character plain
    [InlineData(@"\*.txt", "*.txt", true)]
    [InlineData(@"\*.txt", "a.txt", false)]
    [InlineData(@"a\{b,c\}", "a{b,c}", true)]
    public void PatternsOfTheSpecification(string pattern, string path, bool matches) =>
        Assert.Equal(matches, EditorConfigGlob.Parse(pattern).IsMatch(path));

    [Fact]
    public void AHostilePatternNeitherHangsNorThrows()
    {
        foreach (var pattern in new[]
                 {
                     string.Concat(Enumerable.Repeat("**a", 1300)), new string('{', 4000) + new string('}', 4000),
                     string.Concat(Enumerable.Repeat("{a,", 1000)) + new string('}', 1000), new string('[', 4000), "\\", "[", "[]", "[!]", "{", "}", "{}", "..",
                 })
        {
            EditorConfigGlob.Parse(pattern).IsMatch(new string('a', 200) + "/b");
        }
    }

    [Fact]
    public void TheCloserFileAndTheLaterSectionWin_RootStopsTheSearch()
    {
        Write(".editorconfig", "[*]\nindent_size = 8\nend_of_line = cr");
        Write("project/.editorconfig", "root = true\n[*]\nindent_style = space\nindent_size = 4\nend_of_line = lf\n[*.json]\nindent_size = 2");
        Write("project/web/.editorconfig", "[*.json]\nend_of_line = crlf");

        Assert.Equal(new EditorConfigRules(false, 4, null, LineEnding.Lf), EditorConfig.For(Path.Combine(_folder, "project", "a.cs")));
        Assert.Equal(new EditorConfigRules(false, 2, null, LineEnding.CrLf), EditorConfig.For(Path.Combine(_folder, "project", "web", "b", "a.json")));
    }

    [Fact]
    public void CommentsCaseUnsetAndRubbish()
    {
        var path = Write("a.txt", "");
        Write(".editorconfig", """
            ; comment
            # comment
            indent_size = 3
            ROOT = True
            not a pair
            = nothing
            [*]
            Indent_Style = TAB
            tab_width = 8
            charset = utf-8
            trim_trailing_whitespace = true
            insert_final_newline = TRUE
            end_of_line = whatever
            indent_size = many
            [*.txt]
            charset = unset
            trim_trailing_whitespace = unset
            [broken
            tab_width = 5
            """);
        Assert.Equal(new EditorConfigRules(true, null, 8, null, "unset", false, true), EditorConfig.For(path));
    }

    [Fact]
    public void ACommentAfterAValueIsPartOfTheValue()
    {
        var path = Write("a.txt", "");
        Write(".editorconfig", "root = true\n[*]\nindent_size = 2 ; two");
        Assert.Equal(EditorConfigRules.None, EditorConfig.For(path));
    }

    [Fact]
    public void AnUnreadableOrMissingFileIsNoRules()
    {
        Directory.CreateDirectory(Path.Combine(_folder, ".editorconfig")); // a folder of that name
        Write("sub/.editorconfig", "root = true");
        Assert.Equal(EditorConfigRules.None, EditorConfig.For(Path.Combine(_folder, "sub", "gone", "a.txt")));
        Assert.Equal(EditorConfigRules.None, EditorConfig.For(""));
    }

    [Theory]
    [InlineData("indent_style = tab", true, 4)] // the text has 2 spaces, the settings 4
    [InlineData("indent_style = tab\ntab_width = 8\nindent_size = 4", true, 8)]
    [InlineData("indent_style = tab\nindent_size = 3", true, 3)]
    [InlineData("indent_size = 8", false, 8)]
    [InlineData("indent_style = space", false, 2)]
    [InlineData("indent_style = space\nindent_size = tab\ntab_width = 6", false, 6)]
    [InlineData("charset = utf-8", false, 2)]
    [InlineData("indent_size = 0", false, 2)]
    public void Indentation(string rules, bool tabs, int size)
    {
        var path = Write("a.txt", "");
        Write(".editorconfig", "root = true\n[*]\n" + rules);
        Assert.Equal(new IndentStyle(tabs, size), EditorConfig.For(path).Apply(new IndentStyle(false, 2), new IndentStyle(false, 4)));
    }

    [Theory]
    [InlineData("utf-8", "")]
    [InlineData("utf-8-bom", "EFBBBF")]
    [InlineData("utf-16le", "FFFE")]
    [InlineData("utf-16be", "FEFF")]
    [InlineData("latin1", "")]
    public void EncodingOfANewFile(string charset, string bom)
    {
        var format = new EditorConfigRules(Charset: charset).FormatOfEmpty(TextFile.Decode([]).Format);
        Assert.Equal(bom, Convert.ToHexString(TextFile.Encode("", format)));
        Assert.Equal("Привет", TextFile.Decode(TextFile.Encode("Привет", format)).Text);
    }

    private static string Saved(string text, bool trim, string? final, LineEnding? ending = null)
    {
        var sb = new StringBuilder(text);
        foreach (var (offset, length, replacement) in SaveRules.Edits(text, trim, final, ending))
        {
            sb.Remove(offset, length).Insert(offset, replacement);
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData("a  \r\n\tb\t \n\n  \nc ", "a\r\n\tb\n\n\nc\n")]
    [InlineData("a\n", "a\n")]
    [InlineData("a\n\n", "a\n\n")]
    [InlineData("", "")]
    [InlineData("   ", "")] // an empty file gets no line break
    [InlineData("a\n  ", "a\n")]
    public void TrimsAndEndsWithALineBreak(string text, string expected)
    {
        Assert.Equal(expected, Saved(text, trim: true, "\n"));
        Assert.Empty(SaveRules.Edits(expected, true, "\n"));
    }

    [Fact]
    public void ConvertsLineEndings()
    {
        Assert.Equal("a \nb\nc\n\n", Saved("a \r\nb\rc\n\r\n", false, null, LineEnding.Lf));
        Assert.Equal("a\r\nb\r\n\r\nc", Saved("a\nb\r\n\rc", false, null, LineEnding.CrLf));
        Assert.Equal("a\rb\r", Saved("a\r\nb", true, "\n", LineEnding.Cr));
        Assert.Empty(SaveRules.Edits("a\r\nb\r\n", false, null, LineEnding.CrLf));
    }

    [Fact]
    public void ThisRepositoryKeepsItsSamplesAsTheyAre()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Atoll.slnx")))
        {
            root = root.Parent!;
        }

        var sample = EditorConfig.For(Path.Combine(root.FullName, "samples", "encodings", "x.txt"));
        Assert.False(sample.TrimTrailingWhitespace || sample.InsertFinalNewline);
        Assert.Null(sample.LineEnding);
        Assert.Equal(new EditorConfigRules(false, 4, null, LineEnding.Lf, "utf-8", true, true),
            EditorConfig.For(Path.Combine(root.FullName, "src", "x.cs")));
        Assert.Equal(LineEnding.CrLf, EditorConfig.For(Path.Combine(root.FullName, "tools", "x.ps1")).LineEnding);
    }
}
