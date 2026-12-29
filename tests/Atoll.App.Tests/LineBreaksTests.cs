using Atoll.Core.Editing;
using Atoll.Languages.Lsp;

namespace Atoll.App.Tests;

public class LineBreaksTests
{
    [Fact]
    public void A_formatter_does_not_change_the_line_breaks_of_a_windows_file()
    {
        FileTextEdit[] edits = [new("a.js", 0, 1, 1, 0, "\n"), new("a.js", 1, 0, 1, 0, "x\r\n")];
        Assert.Equal(["\r\n", "x\r\n"], LanguageServerManager.KeepLineBreaks("a\r\nb", edits).Select(e => e.NewText));
        Assert.Same(edits, LanguageServerManager.KeepLineBreaks("a\nb", edits));
    }
}
