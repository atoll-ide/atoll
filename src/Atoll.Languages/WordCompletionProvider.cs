using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Editing;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.Languages;

/// <summary>
/// Words as a fallback for completion (the list shows them only when no language server item fits,
/// see <see cref="CompletionRanking"/>). Words come from the file's context, not from everything open:
/// the file itself, open files of the same language family, and the files it refers to by path
/// (<c>import data from './config.json'</c>, <c>@import 'vars'</c>, <c>include 'x.php'</c>), even
/// closed ones and in another language. Collected off the UI thread and cached per version / file time.
/// </summary>
public sealed class WordCompletionProvider : ICodeCompletionProvider
{
    /// <summary>Other files bigger than this are not scanned (the current one always is).</summary>
    private const int MaxOtherDocumentLength = 2_000_000;

    /// <summary>Referenced files bigger than this are not read.</summary>
    private const long MaxReferencedFileLength = 1_000_000;

    private readonly IEditorService _editor;
    private readonly Func<string?> _rootFolder;
    private readonly Dictionary<IEditorDocument, (int Version, HashSet<string> Words)> _cache = new();
    private readonly Dictionary<IEditorDocument, (int Version, IReadOnlyList<string> Files)> _references = new();
    private readonly Dictionary<string, (DateTime Time, long Length, HashSet<string> Words)> _fileWords = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _fileWordsLock = new();

    public WordCompletionProvider(IEditorService editor, Func<string?> rootFolder)
    {
        _editor = editor;
        _rootFolder = rootFolder;
    }

    public IReadOnlyCollection<char> TriggerCharacters => Array.Empty<char>();

    public void Forget(IEditorDocument document)
    {
        _cache.Remove(document);
        _references.Remove(document);
    }

    public async Task<IReadOnlyList<CodeCompletionItem>> GetCompletionsAsync(CodeCompletionRequest request, CancellationToken cancellationToken)
    {
        // Nothing typed yet (Ctrl+Space on an empty place, after "."): the whole dictionary would only be noise.
        if (request.Prefix.Length == 0)
        {
            return Array.Empty<CodeCompletionItem>();
        }

        var current = request.Document;

        // Texts are read on the UI thread; scanning and reading files happen in the background.
        var toScan = new List<(IEditorDocument Document, int Version, string Text)>();
        var sets = new List<(HashSet<string> Words, string Source)>();
        var openPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in _editor.OpenDocuments)
        {
            openPaths.Add(document.FilePath);
            var isCurrent = ReferenceEquals(document, current);
            if (!isCurrent && !LanguageFamilies.AreRelated(document.LanguageId, current.LanguageId))
            {
                continue;
            }

            if (_cache.TryGetValue(document, out var cached) && cached.Version == document.Version)
            {
                sets.Add((cached.Words, L.T("completion.word", "word")));
            }
            else if (isCurrent || document.Length <= MaxOtherDocumentLength)
            {
                toScan.Add((document, document.Version, document.GetText()));
            }
        }

        var currentText = _references.TryGetValue(current, out var refs) && refs.Version == current.Version
            ? null
            : toScan.FirstOrDefault(d => ReferenceEquals(d.Document, current)).Text ?? current.GetText();
        var root = _rootFolder();
        var path = current.FilePath;
        var version = current.Version;

        var (scanned, referenced) = await Task.Run(() =>
        {
            var scannedDocs = toScan.Select(d =>
            {
                var words = new HashSet<string>(StringComparer.Ordinal);
                WordCollector.Collect(d.Text, words);
                return (d.Document, d.Version, Words: words);
            }).ToList();

            var files = currentText is null ? refs.Files : ReferencedFiles.Find(currentText, path, root, File.Exists);
            var fileSets = files
                .Where(f => !openPaths.Contains(f)) // an open file is read from the editor, with unsaved changes
                .Select(f => (Words: WordsOfFile(f), Source: L.T("completion.from", "from") + Path.GetFileName(f)))
                .Where(s => s.Words is not null)
                .Select(s => (s.Words!, s.Source))
                .ToList();
            return (scannedDocs, (Files: files, Sets: fileSets));
        }, cancellationToken);

        foreach (var (document, docVersion, words) in scanned)
        {
            _cache[document] = (docVersion, words);
            sets.Add((words, L.T("completion.word", "word")));
        }

        _references[current] = (version, referenced.Files);

        // Words of open referenced files of another language (a .json open next to the .ts).
        foreach (var document in _editor.OpenDocuments.Where(d => referenced.Files.Contains(d.FilePath, StringComparer.OrdinalIgnoreCase)
                                                               && !LanguageFamilies.AreRelated(d.LanguageId, current.LanguageId)))
        {
            if (!_cache.TryGetValue(document, out var cached) || cached.Version != document.Version)
            {
                var words = new HashSet<string>(StringComparer.Ordinal);
                WordCollector.Collect(document.GetText(), words);
                cached = (document.Version, words);
                _cache[document] = cached;
            }

            sets.Add((cached.Words, L.T("completion.from", "from") + Path.GetFileName(document.FilePath)));
        }

        sets.AddRange(referenced.Sets);

        // Only words that can match at all (the list starts with the first typed character).
        // A word found in several places is shown once: from a referenced file first (it is context,
        // not a fallback), then from the open files.
        var first = char.ToLowerInvariant(request.Prefix[0]);
        var result = new List<CodeCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (words, source) in sets.OrderBy(s => s.Source == L.T("completion.word", "word") ? 1 : 0))
        {
            var kind = source == L.T("completion.word", "word") ? CodeCompletionKind.Word : CodeCompletionKind.ContextWord;
            foreach (var word in words)
            {
                if (char.ToLowerInvariant(word[0]) == first && seen.Add(word))
                {
                    result.Add(new CodeCompletionItem(word, word, kind, source));
                }
            }
        }

        return result;
    }

    /// <summary>Words of a file on disk, cached by its time and size; null when it cannot be read or is too big.</summary>
    private HashSet<string>? WordsOfFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxReferencedFileLength)
            {
                return null;
            }

            lock (_fileWordsLock)
            {
                if (_fileWords.TryGetValue(path, out var cached) && cached.Time == info.LastWriteTimeUtc && cached.Length == info.Length)
                {
                    return cached.Words;
                }
            }

            var words = new HashSet<string>(StringComparer.Ordinal);
            WordCollector.Collect(File.ReadAllText(path), words);
            lock (_fileWordsLock)
            {
                _fileWords[path] = (info.LastWriteTimeUtc, info.Length, words);
            }

            return words;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
