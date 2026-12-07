using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Atoll.Core.Editing;

/// <summary>A piece of plain text, or a link (<see cref="Url"/> set) shown as <see cref="Text"/>.</summary>
public readonly record struct TextPiece(string Text, string? Url = null);

/// <summary>
/// Splits a message (a language server's question, an error) into text and links:
/// Markdown links <c>[text](https://…)</c> and bare http/https addresses.
/// </summary>
public static partial class TextLinks
{
    // [text](url) or a bare url; trailing punctuation of the sentence is not part of a bare url.
    [GeneratedRegex(@"\[(?<text>[^\]\r\n]+)\]\((?<md>https?://[^\s)]+)\)|(?<url>https?://[^\s<>""'`]+[^\s<>""'`.,;:!?)\]}])")]
    private static partial Regex LinkPattern();

    public static IReadOnlyList<TextPiece> Split(string text)
    {
        var pieces = new List<TextPiece>();
        var position = 0;
        foreach (Match match in LinkPattern().Matches(text))
        {
            if (match.Index > position)
            {
                pieces.Add(new TextPiece(text[position..match.Index]));
            }

            pieces.Add(match.Groups["md"].Success
                ? new TextPiece(match.Groups["text"].Value, match.Groups["md"].Value)
                : new TextPiece(match.Value, match.Value));
            position = match.Index + match.Length;
        }

        if (position < text.Length)
        {
            pieces.Add(new TextPiece(text[position..]));
        }

        return pieces;
    }
}
