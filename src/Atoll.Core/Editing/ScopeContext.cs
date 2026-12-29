using System;
using System.Collections.Generic;

namespace Atoll.Core.Editing;

/// <summary>
/// Where the caret is, from the TextMate scopes of the token under it: which language
/// (a PHP file has HTML outside &lt;?php ?&gt;, an HTML file has JS in &lt;script&gt; and CSS in
/// &lt;style&gt;), and whether it is inside a comment or a string.
/// </summary>
[PluginApi]
public sealed record ScopeContext(string Language, bool InComment, bool InString)
{
    /// <summary>Between the tags of JSX, where markup is written, not in a tag or in a {expression}.</summary>
    public bool InJsxMarkup { get; init; }

    private static readonly Dictionary<string, string> SourceLanguages = new(StringComparer.Ordinal)
    {
        ["js"] = "javascript",
        ["ts"] = "typescript",
        ["tsx"] = "typescriptreact",
        ["css"] = "css",
        ["scss"] = "scss",
        ["less"] = "less",
        ["php"] = "php",
        ["python"] = "python",
        ["cs"] = "csharp",
        ["json"] = "json",
        ["sql"] = "sql",
        ["shell"] = "shellscript",
        ["powershell"] = "powershell",
        ["c"] = "c",
        ["cpp"] = "cpp",
        ["java"] = "java",
        ["go"] = "go",
        ["rust"] = "rust",
        ["yaml"] = "yaml",
    };

    /// <param name="scopes">Scopes of the token, outermost first (as TextMate gives them).</param>
    /// <param name="fileLanguage">Language of the file, used when the scopes say nothing.</param>
    public static ScopeContext FromScopes(IReadOnlyList<string> scopes, string fileLanguage)
    {
        string? language = null;
        var inComment = false;
        var inString = false;

        bool? inMarkup = null;

        // Innermost first: the nearest embedded language wins.
        for (var i = scopes.Count - 1; i >= 0; i--)
        {
            var scope = scopes[i];
            if (scope.StartsWith("comment", StringComparison.Ordinal))
            {
                inComment = true;
            }
            else if (scope.StartsWith("string", StringComparison.Ordinal))
            {
                inString = true;
            }

            inMarkup ??= scope.StartsWith("meta.jsx.children", StringComparison.Ordinal) ? true
                : scope.StartsWith("meta.embedded.expression", StringComparison.Ordinal) || scope.StartsWith("meta.tag", StringComparison.Ordinal) ? false
                : null;
            language ??= LanguageOf(scope);
        }

        return new ScopeContext(language ?? fileLanguage, inComment, inString) { InJsxMarkup = inMarkup == true };
    }

    private static string? LanguageOf(string scope)
    {
        // <?php ... ?> inside HTML, <script> and <style> blocks.
        if (scope.StartsWith("meta.embedded.", StringComparison.Ordinal) || scope.StartsWith("source.", StringComparison.Ordinal))
        {
            var dot = scope.LastIndexOf('.');
            var parts = scope.Split('.');
            // source.js / source.js.embedded.html → "js"; meta.embedded.block.php → "php"
            var key = scope.StartsWith("source.", StringComparison.Ordinal) ? parts[1] : scope[(dot + 1)..];
            return SourceLanguages.GetValueOrDefault(key);
        }

        if (scope.StartsWith("text.html", StringComparison.Ordinal))
        {
            return "html";
        }

        return null;
    }
}
