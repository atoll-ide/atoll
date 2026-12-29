using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Atoll.Core.Localization;
using Atoll.Core.Plugins;
using Atoll.Sdk;

namespace Atoll.Languages.Tests;

/// <summary>
/// The UI texts in the code (L.T, L.Plural, {l:T} in .axaml) and the language packs in plugins/locale-*:
/// every text is translated, nothing stale is left, placeholders match, a key means one English text.
/// </summary>
public sealed class UiLanguagePackTests
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [Fact]
    public void Every_text_call_in_the_code_has_a_literal_key_and_English_text()
    {
        var unreadable = UiTexts.Scan().Unreadable;
        Assert.True(unreadable.Count == 0,
            "These calls must have a literal key and literal English text (no $\"…\", no variables):\n" + string.Join("\n", unreadable));
    }

    [Fact]
    public void A_key_means_one_English_text()
    {
        var conflicts = UiTexts.Scan().Texts
            .GroupBy(t => t.Key)
            .Where(g => g.Select(t => (t.English, t.Other)).Distinct().Count() > 1)
            .Select(g => $"{g.Key}: " + string.Join(" | ", g.Select(t => $"\"{t.English}\" ({t.Where})")))
            .ToList();
        Assert.True(conflicts.Count == 0, "One key, different English texts:\n" + string.Join("\n", conflicts));
    }

    public static TheoryData<string> Packs()
    {
        var data = new TheoryData<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(LanguagePackTests.RepoRoot(), "plugins"), "locale-*").OrderBy(f => f))
        {
            data.Add(Path.GetFileName(folder));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Packs))]
    public void A_language_pack_translates_every_text_and_nothing_else(string folderName)
    {
        var folder = Path.Combine(LanguagePackTests.RepoRoot(), "plugins", folderName);
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(folder, "plugin.json")), ManifestOptions)!;
        Assert.Equal(folderName, manifest.Id);
        Assert.True(manifest.IsUiLanguagePack);
        Assert.Equal(IdeApi.Version, manifest.ApiVersion);

        foreach (var pack in manifest.Contributes!.Localizations)
        {
            Assert.NotEmpty(pack.LocalizedLanguageName);
            var catalog = LanguagePacks.Load(pack.LanguageId, [(folder, pack)]);
            Assert.Empty(catalog.Errors);

            var texts = UiTexts.Scan().Texts.GroupBy(t => t.Key).Select(g => g.First()).ToDictionary(t => t.Key);
            var problems = new List<string>();
            foreach (var text in texts.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                if (text.Other is null)
                {
                    if (catalog.Text(text.Key) is not { } translated)
                    {
                        problems.Add($"not translated: \"{text.Key}\": \"{text.English}\"");
                    }
                    else if (!Placeholders(translated).SetEquals(Placeholders(text.English)))
                    {
                        problems.Add($"placeholders differ: {text.Key}: \"{text.English}\" → \"{translated}\"");
                    }

                    continue;
                }

                if (catalog.PluralForms(text.Key) is not { } forms)
                {
                    problems.Add($"not translated (plural): \"{text.Key}\": \"{text.English}\" / \"{text.Other}\"");
                    continue;
                }

                var needed = Enumerable.Range(0, 200).Select(n => PluralRules.Category(pack.LanguageId, n)).ToHashSet();
                foreach (var category in needed.Where(c => !forms.ContainsKey(c)))
                {
                    problems.Add($"plural form missing: {text.Key}: {PluralRules.Name(category)}");
                }

                var english = Placeholders(text.Other);
                foreach (var (category, form) in forms)
                {
                    var own = Placeholders(form);
                    own.Add(0); // a form may leave the number out: «один файл»
                    english.Add(0);
                    if (!own.SetEquals(english))
                    {
                        problems.Add($"placeholders differ: {text.Key} ({PluralRules.Name(category)}): \"{text.Other}\" → \"{form}\"");
                    }
                }
            }

            var manifestKeys = UiTexts.ManifestKeys();
            foreach (var missing in manifestKeys.Keys.Where(k => (k.EndsWith(".summary") || (k.Contains(".tool.") && k.EndsWith(".description")) || k.Contains(".changes.") || k.Contains(".screenshot.")) && catalog.Text(k) is null))
            {
                problems.Add($"not translated: \"{missing}\": \"{manifestKeys[missing]}\"");
            }

            foreach (var stale in catalog.Keys.Where(k => !texts.ContainsKey(k) && !manifestKeys.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal))
            {
                problems.Add($"not in the code or in a plugin.json / bundles.json any more: {stale}");
            }

            foreach (var key in catalog.Keys.Where(manifestKeys.ContainsKey))
            {
                if (catalog.Text(key) is { } translated && !Placeholders(translated).SetEquals(Placeholders(manifestKeys[key])))
                {
                    problems.Add($"placeholders differ: {key}: \"{manifestKeys[key]}\" → \"{translated}\"");
                }
            }

            Assert.True(problems.Count == 0, $"{folderName} ({pack.LanguageId}):\n" + string.Join("\n", problems));
        }
    }

    private static HashSet<int> Placeholders(string text)
    {
        var set = new HashSet<int>();
        foreach (Match m in Regex.Matches(text.Replace("{{", "").Replace("}}", ""), @"\{(\d+)(?:[,:][^}]*)?\}"))
        {
            set.Add(int.Parse(m.Groups[1].Value));
        }

        return set;
    }
}

/// <summary>The UI texts found in the source: key, English text (and the "other" form of a plural), where.</summary>
internal static class UiTexts
{
    internal sealed record Text(string Key, string English, string? Other, string Where);

    private const string Literal = @"""((?:[^""\\]|\\.)*)""";

    private static readonly Regex TextCall = new(@"\bL\.T\(\s*" + Literal + @"\s*,\s*" + Literal + @"\s*[,)]", RegexOptions.Compiled);

    // L.Plural("key", count, "one", "other"...): the count is any expression without a string literal in it.
    private static readonly Regex PluralCall = new(@"\bL\.Plural\(\s*" + Literal + @"\s*,[^""]*?,\s*" + Literal + @"\s*,\s*" + Literal + @"\s*[,)]", RegexOptions.Compiled);

    private static readonly Regex AnyCall = new(@"\bL\.(T|Plural)\(", RegexOptions.Compiled);

    private static readonly Regex XamlText = new(@"\{l:T\s+'([^']*)'\s*,\s*'([^']*)'\s*\}", RegexOptions.Compiled);

    private static readonly Regex AnyXaml = new(@"\{l:T\b", RegexOptions.Compiled);

    private static (List<Text> Texts, List<string> Unreadable)? _scan;

    /// <summary>
    /// Keys of the texts of every plugin.json and of bundles.json (see ManifestTexts) with their English text:
    /// a language pack may translate exactly these.
    /// </summary>
    public static Dictionary<string, string> ManifestKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var plugins = Path.Combine(LanguagePackTests.RepoRoot(), "plugins");
        foreach (var file in Directory.GetDirectories(plugins).Select(d => Path.Combine(d, "plugin.json")).Where(File.Exists))
        {
            var m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(file), options)!;
            keys[ManifestTexts.PluginName(m.Id)] = m.Name;
            keys[ManifestTexts.PluginDescription(m.Id)] = m.Description;
            keys[ManifestTexts.PluginSummary(m.Id)] = m.Summary;
            if (m.Changes.Length > 0)
            {
                keys[ManifestTexts.PluginChanges(m.Id, m.Version)] = m.Changes;
            }

            foreach (var shot in m.Screenshots)
            {
                keys[ManifestTexts.Screenshot(m.Id, Path.GetFileNameWithoutExtension(shot.File))] = shot.Caption;
            }

            var c = m.Contributes;
            if (c is null)
            {
                continue;
            }

            foreach (var t in c.Tools)
            {
                keys[ManifestTexts.ToolName(m.Id, t.Id)] = t.Name;
                keys[$"plugin.{m.Id}.tool.{t.Id}.description"] = t.Description ?? "";
                keys[$"plugin.{m.Id}.tool.{t.Id}.notice"] = t.Notice ?? "";
            }

            foreach (var s in c.LanguageServers)
            {
                keys[$"plugin.{m.Id}.server.{s.Id}.name"] = s.Name;
                keys[$"plugin.{m.Id}.server.{s.Id}.notice"] = s.Notice ?? "";
                foreach (var (method, answer) in s.Answers.Where(a => a.Value.Message is not null))
                {
                    keys[$"plugin.{m.Id}.server.{s.Id}.answer.{method}"] = answer.Message!;
                }

            }

            foreach (var d in c.Debuggers)
            {
                foreach (var check in d.Checks)
                {
                    keys[ManifestTexts.DebugCheckMessage(m.Id, d.Type, check.Id)] = check.Message;
                }

                foreach (var (filter, label) in d.ExceptionFilterLabels)
                {
                    keys[ManifestTexts.DebugFilterLabel(m.Id, d.Type, filter)] = label;
                }
            }

            foreach (var r in c.Runners)
            {
                keys[$"plugin.{m.Id}.runner.{r.Language}.name"] = r.Name;
            }

            foreach (var cmd in c.Commands)
            {
                keys[$"plugin.{m.Id}.command.{cmd.Id}"] = cmd.Title;
            }

            foreach (var v in c.Views)
            {
                keys[$"plugin.{m.Id}.view.{v.Id}"] = v.Title;
                keys[$"plugin.{m.Id}.view.{v.Id}.toolTip"] = v.ToolTip ?? "";
            }
        }

        using var bundles = JsonDocument.Parse(File.ReadAllText(Path.Combine(plugins, "bundles.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var b in bundles.RootElement.EnumerateArray())
        {
            var id = b.GetProperty("id").GetString()!;
            keys[ManifestTexts.BundleName(id)] = b.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            keys[ManifestTexts.BundleDescription(id)] = b.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
        }

        return keys;
    }

    public static (List<Text> Texts, List<string> Unreadable) Scan()
    {
        if (_scan is { } done)
        {
            return done;
        }

        var root = LanguagePackTests.RepoRoot();
        var texts = new List<Text>();
        var unreadable = new List<string>();
        foreach (var file in SourceFiles(root))
        {
            var source = File.ReadAllText(file);
            var where = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (file.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                var found = XamlText.Matches(source);
                foreach (Match m in found)
                {
                    texts.Add(new Text(m.Groups[1].Value, m.Groups[2].Value, null, where));
                }

                if (AnyXaml.Matches(source).Count != found.Count)
                {
                    unreadable.Add($"{where}: {AnyXaml.Matches(source).Count - found.Count} {{l:T}} without 'key', 'text'");
                }

                continue;
            }

            var read = new HashSet<int>();
            foreach (Match m in TextCall.Matches(source))
            {
                texts.Add(new Text(Unescape(m.Groups[1].Value), Unescape(m.Groups[2].Value), null, where));
                read.Add(m.Index);
            }

            foreach (Match m in PluralCall.Matches(source))
            {
                texts.Add(new Text(Unescape(m.Groups[1].Value), Unescape(m.Groups[2].Value), Unescape(m.Groups[3].Value), where));
                read.Add(m.Index);
            }

            foreach (Match m in AnyCall.Matches(source))
            {
                if (!read.Contains(m.Index))
                {
                    var line = source[..m.Index].Count(c => c == '\n') + 1;
                    unreadable.Add($"{where}:{line}");
                }
            }
        }

        _scan = (texts, unreadable);
        return _scan.Value;
    }

    private static IEnumerable<string> SourceFiles(string root)
    {
        foreach (var top in new[] { "src", "plugins" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, top), "*.*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/bin/") || relative.Contains("/obj/") || relative.EndsWith("/Localization/L.cs") || relative.EndsWith("/UI/TExtension.cs"))
                {
                    continue;
                }

                if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }
        }
    }

    private static string Unescape(string literal)
    {
        if (!literal.Contains('\\'))
        {
            return literal;
        }

        var sb = new StringBuilder();
        for (var i = 0; i < literal.Length; i++)
        {
            if (literal[i] != '\\' || i + 1 >= literal.Length)
            {
                sb.Append(literal[i]);
                continue;
            }

            var c = literal[++i];
            switch (c)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case 'u' when i + 4 < literal.Length:
                    sb.Append((char)Convert.ToInt32(literal.Substring(i + 1, 4), 16));
                    i += 4;
                    break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }
}
