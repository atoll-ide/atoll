using System;
using System.Collections.Generic;
using System.IO;

namespace Atoll.Core.Editing;

/// <summary>
/// Language of a file by its name, as an LSP / VS Code language id ("typescript", "php"...).
/// Plugins use it to pick snippets and language servers.
/// </summary>
public static class LanguageIds
{
    public const string PlainText = "plaintext";

    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ts"] = "typescript", [".mts"] = "typescript", [".cts"] = "typescript",
        [".tsx"] = "typescriptreact",
        [".js"] = "javascript", [".mjs"] = "javascript", [".cjs"] = "javascript",
        [".jsx"] = "javascriptreact",
        [".json"] = "json", [".jsonc"] = "jsonc",
        [".html"] = "html", [".htm"] = "html",
        [".css"] = "css", [".scss"] = "scss", [".less"] = "less",
        [".php"] = "php", [".phtml"] = "php",
        [".py"] = "python", [".pyw"] = "python",
        [".cs"] = "csharp",
        [".c"] = "c", [".h"] = "c",
        [".cpp"] = "cpp", [".cc"] = "cpp", [".cxx"] = "cpp", [".hpp"] = "cpp", [".hh"] = "cpp", [".hxx"] = "cpp",
        [".java"] = "java", [".kt"] = "kotlin", [".go"] = "go", [".rs"] = "rust", [".rb"] = "ruby",
        [".md"] = "markdown", [".markdown"] = "markdown",
        [".yml"] = "yaml", [".yaml"] = "yaml", [".toml"] = "toml",
        [".xml"] = "xml", [".xaml"] = "xml", [".axaml"] = "xml", [".csproj"] = "xml", [".props"] = "xml",
        [".svg"] = "xml",
        [".sql"] = "sql",
        [".sh"] = "shellscript", [".bash"] = "shellscript",
        [".ps1"] = "powershell", [".psm1"] = "powershell",
        [".bat"] = "bat", [".cmd"] = "bat",
        [".vue"] = "vue", [".svelte"] = "svelte",
        [".txt"] = PlainText,
    };

    public static string FromPath(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase))
        {
            return "dockerfile";
        }

        return ByExtension.TryGetValue(Path.GetExtension(path), out var id) ? id : PlainText;
    }
}
