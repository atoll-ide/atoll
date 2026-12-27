using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Atoll.Core.Editing;

/// <summary>
/// A section name of an .editorconfig as a matcher of paths (specification 0.17.2): * and ? within a folder,
/// ** across folders, [seq] and [!seq], {a,b} with nesting, {1..9}, a backslash before a special character.
/// Without a slash the pattern is about the file name in any folder below the .editorconfig.
/// </summary>
public sealed class EditorConfigGlob
{
    /// <summary>The specification asks for 1024 at least; longer names match nothing.</summary>
    private const int MaxLength = 4096;

    private static readonly EditorConfigGlob Nothing = new(null, []);

    private readonly Regex? _regex;
    private readonly IReadOnlyList<(string Group, long Min, long Max)> _numbers;

    private EditorConfigGlob(Regex? regex, IReadOnlyList<(string, long, long)> numbers)
    {
        _regex = regex;
        _numbers = numbers;
    }

    public static EditorConfigGlob Parse(string pattern)
    {
        if (pattern.Length is 0 or > MaxLength || pattern.EndsWith('/'))
        {
            return Nothing;
        }

        try
        {
            var translator = new Translator(pattern);
            var body = translator.Translate();
            var prefix = translator.HasSlash ? "" : "(?:.*/)?";
            // Without backtracking: a pattern from someone else's project cannot hang the IDE.
            var regex = new Regex("^" + prefix + body + "$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.Singleline);
            return new EditorConfigGlob(regex, translator.Numbers);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return Nothing; // too large to be turned into a matcher
        }
    }

    /// <param name="relativePath">The path from the folder of the .editorconfig, with forward slashes.</param>
    public bool IsMatch(string relativePath)
    {
        if (_regex?.Match(relativePath) is not { Success: true } match)
        {
            return false;
        }

        foreach (var (name, min, max) in _numbers)
        {
            var group = match.Groups[name];
            if (group.Success && (!long.TryParse(group.ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                                  || number < min || number > max))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class Translator
    {
        private readonly string _s;
        private readonly Dictionary<int, int> _closing; // "{" → its "}"

        public Translator(string pattern)
        {
            HasSlash = SlashOutsideBrackets(pattern);
            _s = pattern.StartsWith('/') ? pattern[1..] : pattern;
            _closing = PairBraces(_s);
        }

        public bool HasSlash { get; }

        public List<(string Group, long Min, long Max)> Numbers { get; } = [];

        public string Translate() => Range(0, _s.Length);

        private string Range(int from, int to)
        {
            var sb = new StringBuilder();
            for (var i = from; i < to; i++)
            {
                var c = _s[i];
                switch (c)
                {
                    case '\\' when i + 1 < to:
                        sb.Append(Regex.Escape(_s[++i].ToString()));
                        break;
                    case '/' when i + 3 < to && _s[i + 1] == '*' && _s[i + 2] == '*' && _s[i + 3] == '/':
                        sb.Append("/(?:.*/)?"); // a/**/b is also a/b
                        i += 3;
                        break;
                    case '*' when i + 1 < to && _s[i + 1] == '*':
                        sb.Append(".*");
                        i++;
                        break;
                    case '*':
                        sb.Append("[^/]*");
                        break;
                    case '?':
                        sb.Append("[^/]");
                        break;
                    case '[' when BracketEnd(_s, i, to) is var end and > 0:
                        sb.Append(CharacterSet(_s[(i + 1)..end]));
                        i = end;
                        break;
                    case '{' when _closing.TryGetValue(i, out var close) && close < to:
                        sb.Append(Braces(i, close));
                        i = close;
                        break;
                    default:
                        sb.Append(Regex.Escape(c.ToString()));
                        break;
                }
            }

            return sb.ToString();
        }

        private string Braces(int open, int close)
        {
            var commas = new List<int>();
            for (var i = open + 1; i < close; i++)
            {
                if (_s[i] == '\\')
                {
                    i++;
                }
                else if (_s[i] == '[' && BracketEnd(_s, i, close) is var end and > 0)
                {
                    i = end;
                }
                else if (_s[i] == '{' && _closing.TryGetValue(i, out var inner))
                {
                    i = inner;
                }
                else if (_s[i] == ',')
                {
                    commas.Add(i);
                }
            }

            if (commas.Count == 0)
            {
                var body = _s[(open + 1)..close];
                var dots = body.IndexOf("..", StringComparison.Ordinal);
                if (dots > 0 && Number(body[..dots]) is { } min && Number(body[(dots + 2)..]) is { } max && min < max)
                {
                    var name = "n" + Numbers.Count;
                    Numbers.Add((name, min, max));
                    return $"(?<{name}>[+-]?(?:0|[1-9][0-9]*))";
                }

                return @"\{" + Range(open + 1, close) + @"\}"; // {one} is just text
            }

            var sb = new StringBuilder("(?:");
            var start = open + 1;
            foreach (var comma in commas)
            {
                sb.Append(Range(start, comma)).Append('|');
                start = comma + 1;
            }

            return sb.Append(Range(start, close)).Append(')').ToString();
        }

        private static long? Number(string s) =>
            long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;

        private static string CharacterSet(string body)
        {
            var not = body.StartsWith('!');
            var sb = new StringBuilder(not ? "[^/" : "[");
            for (var i = not ? 1 : 0; i < body.Length; i++)
            {
                if (body[i] == '\\' && i + 1 < body.Length)
                {
                    i++;
                }

                sb.Append($"\\u{(int)body[i]:x4}");
            }

            return sb.Append(']').ToString();
        }

        /// <summary>The "]" of a set, or -1 when the "[" is just a character: nothing closes it, or a folder border is inside.</summary>
        private static int BracketEnd(string s, int open, int to)
        {
            for (var i = open + 1; i < to; i++)
            {
                switch (s[i])
                {
                    case '\\':
                        i++;
                        break;
                    case '/':
                        return -1;
                    case ']' when i > open + 1 && !(i == open + 2 && s[open + 1] == '!'):
                        return i;
                }
            }

            return -1;
        }

        private static bool SlashOutsideBrackets(string s)
        {
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\')
                {
                    i++;
                }
                else if (s[i] == '[' && BracketEnd(s, i, s.Length) is var end and > 0)
                {
                    i = end;
                }
                else if (s[i] == '/')
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Pairs of braces; none at all when they do not add up, then every brace is just a character.</summary>
        private static Dictionary<int, int> PairBraces(string s)
        {
            var pairs = new Dictionary<int, int>();
            var open = new Stack<int>();
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\')
                {
                    i++;
                }
                else if (s[i] == '[' && BracketEnd(s, i, s.Length) is var end and > 0)
                {
                    i = end;
                }
                else if (s[i] == '{')
                {
                    open.Push(i);
                }
                else if (s[i] == '}')
                {
                    if (open.Count == 0 || open.Count > 32)
                    {
                        return [];
                    }

                    pairs[open.Pop()] = i;
                }
            }

            return open.Count == 0 ? pairs : [];
        }
    }
}
