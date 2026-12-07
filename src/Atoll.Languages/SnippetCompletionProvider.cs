using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Editing;
using Atoll.Core.Languages;
using Atoll.Sdk;

namespace Atoll.Languages;

/// <summary>
/// Snippets in the VS Code format. Files are read on first use: those the language plugins
/// contribute, then the user's own folder, where <c>&lt;language&gt;.json</c> applies to that language,
/// <c>global.json</c> and <c>*.code-snippets</c> to all (or to the languages in a snippet's "scope").
/// The user's snippets with the same prefix as a plugin's one replace it.
/// Snippets follow the language at the caret, not the file's: in a .php file HTML snippets are
/// offered outside &lt;?php ?&gt; and PHP ones inside; JS ones inside &lt;script&gt;. A scope like
/// <c>html@php</c> means "HTML parts of PHP files". No snippets in comments, strings and after
/// "." / "-&gt;" / "::" (member access), unless the list was opened with Ctrl+Space.
/// </summary>
public sealed class SnippetCompletionProvider : ICodeCompletionProvider
{
    private const string AllLanguages = "*";

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>A file of one language also gets the snippets of the languages it builds on.</summary>
    private static readonly Dictionary<string, string[]> Related = new()
    {
        ["typescript"] = new[] { "javascript" },
        ["javascriptreact"] = new[] { "javascript" },
        ["typescriptreact"] = new[] { "typescript", "javascriptreact", "javascript" },
        ["scss"] = new[] { "css" },
        ["less"] = new[] { "css" },
        ["jsonc"] = new[] { "json" },
    };

    private readonly string _userFolder;
    private IReadOnlyList<SnippetFile> _pluginFiles = Array.Empty<SnippetFile>();
    private Dictionary<string, List<CodeCompletionItem>>? _byLanguage;

    public SnippetCompletionProvider(string userFolder)
    {
        _userFolder = userFolder;
    }

    /// <summary>The snippet files of the enabled language plugins; read again on the next request.</summary>
    public void SetPluginFiles(IReadOnlyList<SnippetFile> files)
    {
        _pluginFiles = files;
        _byLanguage = null;
    }

    public IReadOnlyCollection<char> TriggerCharacters => Array.Empty<char>();

    private static bool IsMemberAccess(string before) =>
        before.EndsWith('.') || before.EndsWith("->", StringComparison.Ordinal) || before.EndsWith("::", StringComparison.Ordinal);

    /// <summary>Forget the loaded files; they are read again on the next request.</summary>
    public void Reload() => _byLanguage = null;

    public async Task<IReadOnlyList<CodeCompletionItem>> GetCompletionsAsync(CodeCompletionRequest request, CancellationToken cancellationToken)
    {
        if (!request.Explicit && (request.Prefix.Length == 0 || request.Context.InComment || request.Context.InString
                                  || IsMemberAccess(request.TextBeforeWord)))
        {
            return Array.Empty<CodeCompletionItem>();
        }

        var snippets = _byLanguage ??= await Task.Run(Load, cancellationToken);

        var language = request.Context.Language;
        var fileLanguage = request.Document.LanguageId;
        var languages = new List<string> { language };
        if (language != fileLanguage)
        {
            languages.Add($"{language}@{fileLanguage}");
        }

        if (Related.TryGetValue(language, out var related))
        {
            languages.AddRange(related);
        }

        languages.Add(AllLanguages);

        var result = new List<CodeCompletionItem>();
        var seenPrefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in languages)
        {
            if (!snippets.TryGetValue(candidate, out var items))
            {
                continue;
            }

            // The file's own language wins over related ones when prefixes repeat.
            result.AddRange(items.Where(i => seenPrefixes.Add(i.Label)));
        }

        return result;
    }

    private Dictionary<string, List<CodeCompletionItem>> Load()
    {
        var byLanguage = new Dictionary<string, List<CodeCompletionItem>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in _pluginFiles)
        {
            try
            {
                ReadFile(file.Path, file.Language, byLanguage);
            }
            catch (Exception)
            {
                // A broken file must not hide the others.
            }
        }

        // User files after the plugins' ones: the same prefix in the same language replaces it.
        if (Directory.Exists(_userFolder))
        {
            foreach (var file in Directory.EnumerateFiles(_userFolder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var extension = Path.GetExtension(file).ToLowerInvariant();
                if (extension is not (".json" or ".code-snippets"))
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(file);
                var fileLanguage = extension == ".code-snippets" || name.Equals("global", StringComparison.OrdinalIgnoreCase)
                    ? AllLanguages
                    : name;
                try
                {
                    ReadFile(file, fileLanguage, byLanguage);
                }
                catch (Exception)
                {
                    // A broken file must not hide the others.
                }
            }
        }

        return byLanguage;
    }

    private static void ReadFile(string file, string fileLanguage, Dictionary<string, List<CodeCompletionItem>> byLanguage)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(file), JsonOptions);
        foreach (var snippet in json.RootElement.EnumerateObject())
        {
            var value = snippet.Value;
            if (value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty("prefix", out var prefixElement)
                || !value.TryGetProperty("body", out var bodyElement))
            {
                continue;
            }

            var body = bodyElement.ValueKind == JsonValueKind.Array
                ? string.Join("\n", bodyElement.EnumerateArray().Select(l => l.GetString() ?? ""))
                : bodyElement.GetString() ?? "";
            var description = value.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString()
                : null;
            var detail = string.IsNullOrWhiteSpace(description) ? snippet.Name : description;

            var prefixes = prefixElement.ValueKind == JsonValueKind.Array
                ? prefixElement.EnumerateArray().Select(p => p.GetString() ?? "").ToList()
                : new List<string> { prefixElement.GetString() ?? "" };

            var languages = value.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.String
                ? scope.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : new[] { fileLanguage };

            foreach (var language in languages)
            {
                if (!byLanguage.TryGetValue(language, out var list))
                {
                    byLanguage[language] = list = new List<CodeCompletionItem>();
                }

                foreach (var prefix in prefixes.Where(p => p.Length > 0))
                {
                    list.RemoveAll(i => i.Label == prefix); // a later file (the user's) replaces it
                    list.Add(new CodeCompletionItem(prefix, body, CodeCompletionKind.Snippet, detail, IsSnippet: true));
                }
            }
        }
    }
}
