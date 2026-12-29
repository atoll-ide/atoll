using System;
using Atoll.Core.Settings;

namespace Atoll.Core.Editing;

/// <summary>Which of a server's hints are shown: servers send all they have, the settings are the IDE's.</summary>
public static class InlayHints
{
    /// <summary>A label longer than this (the type of a big object) is cut.</summary>
    public const int MaxLabel = 32;

    /// <summary>The names of values that say nothing about what they are for.</summary>
    private static readonly string[] LiteralWords =
        ["true", "false", "null", "undefined", "nullptr", "NULL", "nil", "True", "False", "None", "default", "NaN"];

    public static bool ShowsParameter(ParameterHints setting, ReadOnlySpan<char> argument) => setting switch
    {
        ParameterHints.All => true,
        ParameterHints.Literals => IsLiteral(argument),
        _ => false,
    };

    /// <summary>Whether the text starts with a literal: a number, a string (with a prefix too: f"", $"", @"", L""), true, null.</summary>
    public static bool IsLiteral(ReadOnlySpan<char> text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        var first = text[0];
        if (first is '"' or '\'' or '`' || char.IsAsciiDigit(first))
        {
            return true;
        }

        if (first is '-' or '+' or '.')
        {
            return text.Length > 1 && (char.IsAsciiDigit(text[1]) || first != '.' && text[1] == '.');
        }

        var word = 0;
        while (word < text.Length && (char.IsLetterOrDigit(text[word]) || text[word] is '_' or '$' or '@'))
        {
            word++;
        }

        if (word is > 0 and <= 3 && word < text.Length && text[word] is '"' or '\'')
        {
            return true;
        }

        foreach (var literal in LiteralWords)
        {
            if (text[..word].SequenceEqual(literal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One line, not too long.</summary>
    public static string Shorten(string label)
    {
        label = label.ReplaceLineEndings(" ").Trim();
        return label.Length <= MaxLabel ? label : label[..(MaxLabel - 1)].TrimEnd() + "…";
    }
}
