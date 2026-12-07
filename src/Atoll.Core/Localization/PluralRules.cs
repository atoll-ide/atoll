using System;

namespace Atoll.Core.Localization;

/// <summary>The plural categories of Unicode CLDR that matter for whole numbers.</summary>
public enum PluralCategory
{
    One,
    Few,
    Many,
    Other,
}

/// <summary>
/// Which plural form a whole number takes in a language (the integer part of the Unicode CLDR plural rules).
/// .NET has no such rules built in. Languages that are not listed use "one" for 1 and "other" for the rest,
/// as English does.
/// </summary>
public static class PluralRules
{
    public static PluralCategory Category(string language, long count)
    {
        var n = Math.Abs(count);
        var mod10 = n % 10;
        var mod100 = n % 100;
        switch (Base(language))
        {
            case "ru" or "uk" or "be":
                if (mod10 == 1 && mod100 != 11)
                {
                    return PluralCategory.One;
                }

                return mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? PluralCategory.Few : PluralCategory.Many;

            case "pl":
                if (n == 1)
                {
                    return PluralCategory.One;
                }

                return mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? PluralCategory.Few : PluralCategory.Many;

            case "cs" or "sk":
                return n == 1 ? PluralCategory.One : n is >= 2 and <= 4 ? PluralCategory.Few : PluralCategory.Other;

            case "fr" or "pt":
                return n is 0 or 1 ? PluralCategory.One : PluralCategory.Other;

            case "ja" or "zh" or "ko" or "vi" or "th" or "id":
                return PluralCategory.Other;

            default:
                return n == 1 ? PluralCategory.One : PluralCategory.Other;
        }
    }

    /// <summary>"pt-BR" → "pt".</summary>
    private static string Base(string language)
    {
        var dash = language.IndexOfAny(['-', '_']);
        return (dash < 0 ? language : language[..dash]).ToLowerInvariant();
    }

    public static string Name(PluralCategory category) => category switch
    {
        PluralCategory.One => "one",
        PluralCategory.Few => "few",
        PluralCategory.Many => "many",
        _ => "other",
    };
}
