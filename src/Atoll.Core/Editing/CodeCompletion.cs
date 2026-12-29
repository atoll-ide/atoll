using System;
using System.Collections.Generic;
using System.Linq;
using Atoll.Core.Search;

namespace Atoll.Core.Editing;

/// <summary>What a completion item is; decides its icon and, a little, its order.</summary>
[PluginApi]
public enum CodeCompletionKind
{
    Text,
    Keyword,
    Snippet,
    Variable,
    Field,
    Property,
    Method,
    Function,
    Class,
    Interface,
    Module,
    Constant,
    Enum,
    File,

    /// <summary>A link target: a heading or a document (markdown links).</summary>
    Reference,
    Other,

    /// <summary>A plain word found in a file (not from a language server): only a fallback.</summary>
    Word,

    /// <summary>
    /// A word from a file the current one refers to (import './config.json', open('data.json')):
    /// the file's context, so it stays next to the server's items instead of being a fallback.
    /// </summary>
    ContextWord,
}

/// <summary>An extra edit made when an item is inserted (an import at the top): LSP positions, zero-based.</summary>
[PluginApi]
public sealed record CompletionTextEdit(int StartLine, int StartCharacter, int EndLine, int EndCharacter, string NewText);

/// <summary>
/// One suggestion in the editor's completion list.
/// </summary>
/// <param name="Label">What the list shows and what the typed prefix is matched against.</param>
/// <param name="InsertText">What replaces the prefix; a VS Code snippet when <paramref name="IsSnippet"/>.</param>
/// <param name="Detail">Short hint on the right (type, signature, snippet name).</param>
/// <param name="SortText">Optional sort key from the provider (LSP sortText); lower comes first among equal matches.</param>
/// <param name="FilterText">
/// What the typed prefix is matched against when it differs from the label: "@media" is shown, but the
/// prefix starts after the "@" already typed, so it is matched against "media".
/// </param>
/// <param name="Preselect">The provider thinks this is the item the user wants here (LSP preselect).</param>
/// <param name="Documentation">Markdown shown next to the list for the selected item; may come later (resolve).</param>
/// <param name="FullDetail">The whole detail when it has several lines (a type spelled out), for the details island; the row shows <paramref name="Detail"/>.</param>
/// <param name="AdditionalEdits">Edits elsewhere in the file made together with the insertion (auto-import); may come with resolve.</param>
/// <param name="CommitCharacters">Typing one of these while the item is selected inserts it first (".", "(").</param>
[PluginApi]
public sealed record CodeCompletionItem(
    string Label,
    string InsertText,
    CodeCompletionKind Kind,
    string? Detail = null,
    bool IsSnippet = false,
    string? SortText = null,
    string? FilterText = null,
    bool Preselect = false,
    string? Documentation = null,
    string? FullDetail = null,
    IReadOnlyList<CompletionTextEdit>? AdditionalEdits = null,
    string? CommitCharacters = null)
{
    /// <summary>
    /// Characters before the word that the item replaces too: "ul>" of the abbreviation "ul>li". They must still be
    /// there when the item is inserted.
    /// </summary>
    public string? ReplacesBefore { get; init; }

    /// <summary>Made from what is typed so far (an abbreviation): the providers are asked again after the next character.</summary>
    public bool DependsOnTypedText { get; init; }

    /// <summary>The text the prefix is matched against.</summary>
    public string MatchText => FilterText ?? Label;

    /// <summary>A plain word from a file, not something a language server or a snippet knows.</summary>
    public bool IsWord => Kind == CodeCompletionKind.Word;

    /// <summary>Comes from a language server (or another smart source), not a word or a snippet.</summary>
    public bool IsSmart => Kind is not (CodeCompletionKind.Word or CodeCompletionKind.ContextWord or CodeCompletionKind.Snippet);
}

/// <summary>
/// Items the user picked recently, most recent first, so they come first next time (like VS Code's
/// "recently used" and JetBrains' learning). Kept for the session.
/// </summary>
public sealed class CompletionHistory
{
    private const int Capacity = 200;
    private readonly Dictionary<string, long> _picked = new(StringComparer.Ordinal);
    private long _clock;

    public void Record(CodeCompletionItem item)
    {
        _picked[Key(item)] = ++_clock;
        if (_picked.Count > Capacity)
        {
            _picked.Remove(_picked.MinBy(p => p.Value).Key);
        }
    }

    /// <summary>Larger for later picks, 0 when never picked.</summary>
    public long RecencyOf(CodeCompletionItem item) => _picked.TryGetValue(Key(item), out var stamp) ? stamp : 0;

    private static string Key(CodeCompletionItem item) => $"{(int)item.Kind}:{item.Label}";
}

/// <summary>Filters and orders completion items for the typed prefix.</summary>
public static class CompletionRanking
{
    /// <summary>
    /// Items that fuzzy-match the prefix and start with its first character (case-insensitive), best
    /// first: exact-case prefix, then any-case prefix, then fuzzy. Within that: what the user picked
    /// recently, then language server items, snippets, words; then the provider's sort key (the
    /// server knows that a local variable fits better than a global), the match score, shorter labels
    /// and the alphabet. Duplicates (same label and kind) are dropped. Plain words are only a fallback,
    /// as in VS Code: they are shown when no language server item matches. Words of referenced files
    /// (<see cref="CodeCompletionKind.ContextWord"/>) always stay: they are the file's context, and a
    /// prefix match among them comes before the server's fuzzy matches.
    /// </summary>
    public static List<CodeCompletionItem> Filter(string prefix, IEnumerable<CodeCompletionItem> items, int max = 200,
        CompletionHistory? history = null)
    {
        var all = items as IReadOnlyCollection<CodeCompletionItem> ?? items.ToList();
        var seen = new HashSet<(string, CodeCompletionKind)>();
        var scored = new List<(CodeCompletionItem Item, int Group, int Score)>();

        foreach (var item in all)
        {
            if (!seen.Add((item.Label, item.Kind)))
            {
                continue;
            }

            if (prefix.Length == 0)
            {
                scored.Add((item, 2, 0));
                continue;
            }

            var text = item.MatchText;
            if (text.Length == 0 || char.ToLowerInvariant(text[0]) != char.ToLowerInvariant(prefix[0]))
            {
                continue;
            }

            if (text == prefix && !item.IsSnippet)
            {
                continue; // the word is already typed in full: nothing to complete
            }

            int group;
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                group = 0;
            }
            else if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                group = 1;
            }
            else if (FuzzyMatcher.Score(prefix, text) is not null)
            {
                group = 2;
            }
            else
            {
                continue;
            }

            scored.Add((item, group, FuzzyMatcher.Score(prefix, text) ?? 0));
        }

        if (scored.Any(x => x.Item.IsSmart))
        {
            var smartLabels = scored.Where(x => x.Item.IsSmart).Select(x => x.Item.Label).ToHashSet(StringComparer.Ordinal);
            scored.RemoveAll(x => x.Item.IsWord || (x.Item.Kind == CodeCompletionKind.ContextWord && smartLabels.Contains(x.Item.Label)));
        }

        return scored
            .OrderBy(x => x.Group)
            .ThenByDescending(x => history?.RecencyOf(x.Item) ?? 0)
            .ThenBy(x => x.Item.IsSmart ? 0 : x.Item.Kind == CodeCompletionKind.Snippet ? 1 : 2)
            .ThenBy(x => x.Item.SortText ?? "", StringComparer.Ordinal)
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Item.Label.Length)
            .ThenBy(x => x.Item.Label, StringComparer.Ordinal)
            .Take(max)
            .Select(x => x.Item)
            .ToList();
    }

    /// <summary>Letters, digits, '_' and '$' (PHP and JS variables) make up words for completion.</summary>
    public static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
