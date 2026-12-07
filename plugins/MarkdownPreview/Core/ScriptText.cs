using System.Collections.Generic;
using System.Text;

namespace MarkdownPreview.Core;

/// <summary>
/// &lt;sub&gt;/&lt;sup&gt; text as Unicode subscript or superscript characters ("H₂O", "x²"), which sit
/// right in the line. Text with a character that has no such form is left to a smaller font.
/// </summary>
public static class ScriptText
{
    private static readonly Dictionary<char, char> Superscript = Map(
        "0123456789+-=()ni", "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ⁿⁱ");

    private static readonly Dictionary<char, char> Subscript = Map(
        "0123456789+-=()aehklmnopstx", "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎ₐₑₕₖₗₘₙₒₚₛₜₓ");

    /// <summary>The converted text, or null if some character has no sub/superscript form.</summary>
    public static string? Convert(string text, bool superscript)
    {
        if (text.Length == 0)
        {
            return null;
        }

        var map = superscript ? Superscript : Subscript;
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!map.TryGetValue(c, out var converted))
            {
                return null;
            }

            result.Append(converted);
        }

        return result.ToString();
    }

    private static Dictionary<char, char> Map(string from, string to)
    {
        var map = new Dictionary<char, char>();
        for (var i = 0; i < from.Length; i++)
        {
            map[from[i]] = to[i];
        }

        return map;
    }
}
