using Atoll.Core.Files;

namespace Atoll.Core.Tests;

public sealed class DelimitedTextTests
{
    [Fact]
    public void Quotes_hold_delimiters_line_breaks_and_doubled_quotes()
    {
        var table = DelimitedText.Parse("name,note,price\r\n\"Smith, John\",\"says \"\"hi\"\"\nand bye\",10\r\nAnna,,7", ',');

        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(["name", "note", "price"], table.Rows[0]);
        Assert.Equal(["Smith, John", "says \"hi\"\nand bye", "10"], table.Rows[1]);
        Assert.Equal(["Anna", "", "7"], table.Rows[2]);
        Assert.Equal(3, table.Columns);
        Assert.False(table.Truncated);
        Assert.Equal([0, 1, 3], table.RowLines); // the second row spans two lines of the file
    }

    [Fact]
    public void A_trailing_line_break_adds_no_empty_row_and_ragged_rows_count_the_widest()
    {
        var table = DelimitedText.Parse("a;b\n1;2;3\n", ';');

        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(3, table.Columns);
    }

    [Fact]
    public void Rows_over_the_limit_are_cut_off_and_said_so()
    {
        var table = DelimitedText.Parse("h\n1\n2\n3\n4\n", ',', maxRows: 3);

        Assert.Equal(3, table.Rows.Count);
        Assert.True(table.Truncated);
    }

    [Theory]
    [InlineData("data.csv", "a,b,c\n1,2,3", ',')]
    [InlineData("data.csv", "Имя;Сумма;Дата\n\"Иванов, И.\";10,5;01.02.2026", ';')] // a spreadsheet in a comma-decimal locale
    [InlineData("data.csv", "a\tb\tc", '\t')]
    [InlineData("data.tsv", "a,b,c", '\t')]
    [InlineData("data.csv", "\"x,y,z\";w", ';')] // commas inside quotes do not count
    public void The_delimiter_is_guessed_from_the_first_line(string path, string text, char expected) =>
        Assert.Equal(expected, DelimitedText.DelimiterFor(path, text));
}
