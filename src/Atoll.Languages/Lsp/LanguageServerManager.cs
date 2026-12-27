using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Atoll.Core.Editing;
using Atoll.Core.Languages;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using Atoll.Core.Localization;

namespace Atoll.Languages.Lsp;

/// <summary>
/// Runs language servers for open documents. A server starts when the first file of its languages
/// is opened (one per server and project folder) and is stopped a few minutes after its last file
/// is closed. Documents are kept in sync; diagnostics go to the editor; completion is offered
/// through <see cref="ICodeCompletionProvider"/>. A missing server is offered for installation once.
/// </summary>
public sealed partial class LanguageServerManager : ICodeCompletionProvider, ICodeCompletionResolver, IHoverProvider, ISignatureHelpProvider,
    IDefinitionProvider, IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(3);

    /// <summary>For downloading Node.js; a generic client name, nothing about the user.</summary>
    private static System.Net.Http.HttpClient Http => VerifiedDownload.Http;

    private const int MaxRestarts = 3;

    private readonly IIdeHost _host;
    private IReadOnlyList<ServerDefinition> _definitions;
    private readonly ServerInstaller _installer;
    private readonly LanguagesSettings _settings;
    private readonly Dictionary<string, ServerEntry> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<IEditorDocument, ServerEntry> _documents = new();
    private readonly HashSet<string> _offeredThisSession = new();
    private readonly HashSet<string> _installing = new();
    private readonly List<ServerDefinition> _pendingOffers = new();
    private bool _offering;
    private readonly Dictionary<string, int> _restarts = new();
    private readonly DispatcherTimer _idleTimer;
    private bool _disposed;
    private readonly ServerSettingsExtras _extras;

    public LanguageServerManager(IIdeHost host, IReadOnlyList<ServerDefinition> definitions, ServerInstaller installer,
        LanguagesSettings settings, Func<Task<CompilerContext?>>? compilerProvider = null, ServerSettingsExtras? extras = null)
    {
        _host = host;
        _extras = extras ?? new ServerSettingsExtras();
        _extras.Changed += OnExtraSettingsChanged;
        CompilerProvider = compilerProvider;
        _definitions = definitions;
        _installer = installer;
        _settings = settings;

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _idleTimer.Tick += (_, _) => StopIdleServers();
        _idleTimer.Start();

        host.Editor.DocumentOpened += OnDocumentOpened;
        host.Editor.DocumentClosed += OnDocumentClosed;
        host.FileSaved += OnFileSaved;
        host.TrustChanged += OnTrustChanged;

        foreach (var document in host.Editor.OpenDocuments)
        {
            OnDocumentOpened(document);
        }
    }

    public IReadOnlyList<ServerDefinition> Definitions => _definitions;

    /// <summary>
    /// A language plugin was turned on or off: servers that are no longer defined are stopped
    /// (their underlines removed), open files of newly defined languages get theirs.
    /// </summary>
    public void SetDefinitions(IReadOnlyList<ServerDefinition> definitions)
    {
        if (_disposed)
        {
            return;
        }

        _definitions = definitions;
        foreach (var definition in _servers.Values.Select(s => s.Definition).Distinct().Where(d => !definitions.Contains(d)).ToList())
        {
            StopServersOf(definition);
        }

        foreach (var document in _host.Editor.OpenDocuments.Where(d => !_documents.ContainsKey(d)).ToList())
        {
            OnDocumentOpened(document);
        }
    }

    /// <summary>
    /// The user trusted a folder or took trust away: servers of folders no longer trusted stop, open files of
    /// folders trusted now get theirs (docs/SECURITY.md, S3).
    /// </summary>
    private void OnTrustChanged()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var entry in _servers.Values.Where(s => !_host.IsTrusted(s.Root)).ToList())
        {
            StopServer(entry);
        }

        foreach (var document in _host.Editor.OpenDocuments.Where(d => !_documents.ContainsKey(d)).ToList())
        {
            OnDocumentOpened(document);
        }
    }

    /// <summary>Stops every running server of a definition and removes its underlines.</summary>
    /// <summary>Another plugin added or took back settings of a server: the running ones are told.</summary>
    private void OnExtraSettingsChanged(string serverId)
    {
        foreach (var entry in _servers.Values.Where(e => string.Equals(e.Definition.Id, serverId, StringComparison.OrdinalIgnoreCase)))
        {
            entry.Client?.SettingsChanged();
        }
    }

    private void StopServersOf(ServerDefinition definition)
    {
        foreach (var entry in _servers.Values.Where(s => ReferenceEquals(s.Definition, definition)).ToList())
        {
            StopServer(entry);
        }
    }

    /// <summary>Stops one server and forgets its documents (their underlines removed). One still starting is stopped once it is up.</summary>
    private void StopServer(ServerEntry entry)
    {
        _servers.Remove(entry.Key);
        foreach (var document in entry.Documents)
        {
            document.Changed -= OnDocumentChanged;
            _documents.Remove(document);
            _host.Editor.SetDiagnostics(document, entry.Definition.Id, Array.Empty<EditorDiagnostic>());
        }

        entry.Documents.Clear();
        entry.Opened.Clear();
        if (entry.Client is { } client)
        {
            client.Exited -= OnServerExited;
            _ = client.StopAsync();
        }
    }

    /// <summary>The entry is still the one in use (not stopped or replaced while its server was starting).</summary>
    private bool IsCurrent(ServerEntry entry) => _servers.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry);

    /// <summary>The servers' own trigger characters plus the ones their plugins add ("@" for CSS at-rules).</summary>
    public IReadOnlyCollection<char> TriggerCharacters =>
        _servers.Values.Where(s => s.Client is not null)
            .SelectMany(s => s.Client!.TriggerCharacters.Concat(s.Definition.CompletionTriggers.Where(t => t.Length == 1).Select(t => t[0])))
            .Distinct()
            .ToArray();

    // ---------- Documents ----------

    private ServerDefinition? DefinitionFor(IEditorDocument document) =>
        _definitions.FirstOrDefault(d => d.Languages.Contains(document.LanguageId));

    /// <summary>
    /// Files longer than this (characters) are not given to language servers: a server analyses the whole
    /// file, and a 12 MB generated file took gigabytes and millions of diagnostics. The editor still
    /// opens them (without highlighting above 10 MB).
    /// </summary>
    public const int MaxServerDocumentLength = 3_000_000;

    private void OnDocumentOpened(IEditorDocument document)
    {
        if (_disposed || DefinitionFor(document) is not { } definition)
        {
            return;
        }

        if (document.Length > MaxServerDocumentLength)
        {
            _host.SetStatus(L.T("lsp.fileTooLarge.1", "{0}: the file is larger than {1} million characters —", System.IO.Path.GetFileName(document.FilePath), MaxServerDocumentLength / 1_000_000) +
                            L.T("lsp.fileTooLarge.2", "no language server is started for it (hints, errors and rename are unavailable)"));
            return;
        }

        // A server may run the project's code (its build, its own TypeScript, its Python): only for files of a
        // trusted folder. Not even the offer to install one in a folder the user has not trusted yet.
        if (!_host.IsTrusted(RootFor(document)))
        {
            return;
        }

        if (!IsReady(definition))
        {
            if (definition.UsesCompiler && CompilerProvider is not null && _compiler is not { IsCompleted: true })
            {
                _ = OpenWhenCompilerKnownAsync(document);
                return;
            }

            _ = OfferInstallAsync(definition);
            return;
        }

        var root = RootFor(document);
        var key = $"{definition.Id}|{root}";
        if (!_servers.TryGetValue(key, out var entry))
        {
            entry = new ServerEntry(key, definition, root);
            _servers[key] = entry;
            _ = StartAsync(entry);
        }

        _documents[document] = entry;
        entry.Documents.Add(document);
        document.Changed += OnDocumentChanged;
        if (entry.Client is { } client)
        {
            client.DidOpen(document);
            entry.Opened.Add(document);
        }
        // Otherwise didOpen is sent with the current text once the server is up.
    }

    private void OnDocumentChanged(IEditorDocument document, DocumentChange change)
    {
        if (_documents.TryGetValue(document, out var entry) && entry.Client is { } client && entry.Opened.Contains(document))
        {
            client.DidChange(document, change);
        }
    }

    private void OnDocumentClosed(IEditorDocument document)
    {
        document.Changed -= OnDocumentChanged;
        _rawDiagnostics.Remove(document);
        if (!_documents.Remove(document, out var entry))
        {
            return;
        }

        entry.Documents.Remove(document);
        if (entry.Opened.Remove(document) && entry.Client is { } client)
        {
            client.DidClose(document);
        }

        entry.LastUsed = DateTime.UtcNow;
    }

    private void OnFileSaved(string path)
    {
        var document = _documents.Keys.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (document is not null && _documents[document].Client is { } client)
        {
            client.DidSave(path);
        }
    }

    /// <summary>The open folder when the file is inside it, else the file's own folder.</summary>
    private string RootFor(IEditorDocument document)
    {
        var folder = Path.GetDirectoryName(document.FilePath) ?? "";
        if (_host.RootFolder is { } root)
        {
            var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(document.FilePath).StartsWith(full, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(root);
            }
        }

        return folder;
    }

    // ---------- Server lifetime ----------

    private async Task StartAsync(ServerEntry entry)
    {
        var definition = entry.Definition;
        var serverDir = _installer.FolderOf(definition);
        var pluginDir = _installer.DataFolderOf(definition);
        CompilerLaunch? withCompiler = null;
        if (definition.UsesCompiler)
        {
            entry.Compiler = await CompilerAsync();
            withCompiler = definition.LaunchWith(entry.Compiler, File.Exists);
            if (_disposed || !IsCurrent(entry))
            {
                entry.Ready.TrySetResult(null);
                return;
            }
        }

        var (launch, problem) = withCompiler?.Program is { } program
            ? (new ServerLaunch(program, definition.ArgsFor(serverDir, pluginDir)), (string?)null)
            : _installer.FindLaunch(definition);
        if (launch is null)
        {
            entry.Ready.TrySetResult(null);
            _servers.Remove(entry.Key);
            _host.SetStatus(L.T("lsp.cannotStart", "{0}: {1}, language hints are off", definition.Name, problem));
            return;
        }

        if (withCompiler is { Args.Count: > 0 })
        {
            launch = launch with { Arguments = launch.Arguments.Concat(withCompiler.Args).ToList() };
        }

        try
        {
            Directory.CreateDirectory(pluginDir);
            var options = definition.InitializationOptionsFor(serverDir, pluginDir);
            var client = await LspClient.StartAsync(definition.Name, launch.FileName, launch.Arguments, entry.Root, options,
                section => definition.SettingsFor(section, serverDir, pluginDir, _extras.For(definition.Id)), CancellationToken.None, withCompiler?.Environment);

            if (_disposed || !IsCurrent(entry))
            {
                entry.Ready.TrySetResult(null);
                await client.StopAsync();
                return;
            }

            entry.Client = client;
            client.Diagnostics += OnDiagnostics;
            client.Exited += OnServerExited;
            client.ApplyEdit = async edit => await _host.Editor.ApplyEditAsync(edit) > 0 || edit.Edits.Count == 0;
            client.AskUser = (message, _, choices) =>
                new Atoll.Sdk.UI.ChoiceDialog(L.T("lsp.serverTitle", "Server {0}", definition.Name), message, choices).ShowDialog<string?>(_host.Window);
            foreach (var document in entry.Documents)
            {
                client.DidOpen(document);
                entry.Opened.Add(document);
            }

            _host.SetStatus(L.T("lsp.started", "{0}: the language server is running", definition.Name));
            entry.Ready.TrySetResult(client);
            foreach (var document in entry.Documents.ToList())
            {
                _host.Editor.LanguageFeaturesChanged(document);
            }
        }
        catch (Exception ex)
        {
            entry.Ready.TrySetResult(null);
            if (!IsCurrent(entry))
            {
                return; // replaced while starting: its documents belong to the new server
            }

            _servers.Remove(entry.Key);
            foreach (var document in entry.Documents)
            {
                document.Changed -= OnDocumentChanged;
                _documents.Remove(document);
            }

            _host.SetStatus(L.T("lsp.startFailed", "{0}: the server did not start: {1}", definition.Name, ex.Message));
        }
    }

    /// <summary>
    /// The server of a document, waiting while it starts (a just installed server: the first start of a
    /// new program can take seconds while the antivirus checks it). Null without a server.
    /// </summary>
    private async Task<LspClient?> ClientForAsync(IEditorDocument document, CancellationToken cancellationToken)
    {
        if (ClientFor(document) is { } ready)
        {
            return ready;
        }

        if (!_documents.TryGetValue(document, out var entry))
        {
            return null;
        }

        await entry.Ready.Task.WaitAsync(cancellationToken);
        return ClientFor(document);
    }

    private void OnServerExited(LspClient client)
    {
        var entry = _servers.Values.FirstOrDefault(s => ReferenceEquals(s.Client, client));
        if (entry is null)
        {
            return;
        }

        _servers.Remove(entry.Key);
        var documents = entry.Documents.ToList();
        foreach (var document in documents)
        {
            document.Changed -= OnDocumentChanged;
            _documents.Remove(document);
            _host.Editor.SetDiagnostics(document, entry.Definition.Id, Array.Empty<EditorDiagnostic>());
        }

        var restarts = _restarts.GetValueOrDefault(entry.Definition.Id) + 1;
        _restarts[entry.Definition.Id] = restarts;
        if (restarts > MaxRestarts)
        {
            _host.SetStatus(L.T("lsp.crashing", "{0}: the server keeps crashing, hints are off until the IDE restarts. {1}", entry.Definition.Name, LastLine(client.StderrTail)));
            return;
        }

        _host.SetStatus(L.T("lsp.restarting", "{0}: the server stopped, starting it again", entry.Definition.Name));
        foreach (var document in documents.Where(d => _host.Editor.OpenDocuments.Contains(d)))
        {
            OnDocumentOpened(document);
        }
    }

    private void StopIdleServers()
    {
        var now = DateTime.UtcNow;
        foreach (var entry in _servers.Values.Where(s => s.Documents.Count == 0 && now - s.LastUsed > IdleTimeout).ToList())
        {
            _servers.Remove(entry.Key);
            if (entry.Client is { } client)
            {
                client.Exited -= OnServerExited;
                _ = client.StopAsync();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _extras.Changed -= OnExtraSettingsChanged;
        _disposed = true;
        _idleTimer.Stop();
        _host.Editor.DocumentOpened -= OnDocumentOpened;
        _host.Editor.DocumentClosed -= OnDocumentClosed;
        _host.FileSaved -= OnFileSaved;
        _host.TrustChanged -= OnTrustChanged;

        foreach (var (document, entry) in _documents)
        {
            document.Changed -= OnDocumentChanged;
            _host.Editor.SetDiagnostics(document, entry.Definition.Id, Array.Empty<EditorDiagnostic>());
        }

        _documents.Clear();
        foreach (var entry in _servers.Values)
        {
            if (entry.Client is { } client)
            {
                client.Exited -= OnServerExited;
                _ = client.StopAsync();
            }
        }

        _servers.Clear();
    }

    // ---------- Diagnostics and completion ----------

    private void OnDiagnostics(string uri, List<LspDiagnostic> diagnostics)
    {
        string path;
        try
        {
            path = LspMapping.UriToPath(uri);
        }
        catch (UriFormatException)
        {
            return;
        }

        var document = _documents.Keys.FirstOrDefault(d => string.Equals(
            Path.GetFullPath(d.FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        if (document is null)
        {
            return;
        }

        _rawDiagnostics[document] = diagnostics;
        var source = _documents[document].Definition.Id;
        var converted = diagnostics.Select(d => new EditorDiagnostic(
                document.GetOffset(d.StartLine, d.StartCharacter),
                document.GetOffset(d.EndLine, d.EndCharacter),
                d.Severity, d.Message, d.Code))
            .ToList();
        _host.Editor.SetDiagnostics(document, source, converted);
    }

    /// <summary>The running server of a document, or null (not started yet, or no server for its language).</summary>
    private LspClient? ClientFor(IEditorDocument document) =>
        _documents.TryGetValue(document, out var entry) && entry.Opened.Contains(document) ? entry.Client : null;

    public async Task<EditorHover?> GetHoverAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (ClientFor(document) is not { } client)
        {
            return null;
        }

        if (await client.HoverAsync(document, offset, cancellationToken) is not { } hover)
        {
            return await HoverFromCompletionAsync(client, document, offset, cancellationToken);
        }

        int? start = null, end = null;
        if (hover is { StartLine: { } sl, StartCharacter: { } sc, EndLine: { } el, EndCharacter: { } ec })
        {
            start = document.GetOffset(sl, sc);
            end = document.GetOffset(el, ec);
        }

        return new EditorHover(hover.Markdown, start, end);
    }

    /// <summary>
    /// Servers that describe "@media" or "@include" in their completion list but not on hover (the CSS
    /// server): the description of the completion item with the same name is shown instead.
    /// </summary>
    private static async Task<EditorHover?> HoverFromCompletionAsync(LspClient client, IEditorDocument document, int offset,
        CancellationToken cancellationToken)
    {
        var text = document.GetText();
        if (offset >= text.Length || !IsWordChar(text[offset]))
        {
            return null;
        }

        var start = offset;
        var end = offset;
        while (start > 0 && (IsWordChar(text[start - 1]) || text[start - 1] == '-'))
        {
            start--;
        }

        while (end < text.Length && (IsWordChar(text[end]) || text[end] == '-'))
        {
            end++;
        }

        if (start == 0 || text[start - 1] != '@')
        {
            return null; // only at-words: elsewhere a missing hover means there is nothing to say
        }

        var word = text[(start - 1)..end];
        var completions = await client.CompletionAsync(document, end, null, cancellationToken);
        var match = completions.FirstOrDefault(c => c.Item.Label == word && !string.IsNullOrWhiteSpace(c.Documentation));
        return match is null
            ? null
            : new EditorHover($"```{document.LanguageId}\n{word}\n```\n\n{match.Documentation}", start - 1, end);

        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    IReadOnlyCollection<char> ISignatureHelpProvider.TriggerCharacters =>
        _servers.Values.Where(s => s.Client is not null).SelectMany(s => s.Client!.SignatureTriggerCharacters).Distinct().ToArray();

    IReadOnlyCollection<char> ISignatureHelpProvider.RetriggerCharacters =>
        _servers.Values.Where(s => s.Client is not null).SelectMany(s => s.Client!.SignatureRetriggerCharacters).Distinct().ToArray();

    public Task<SignatureHelp?> GetSignatureHelpAsync(IEditorDocument document, int offset, char? triggerCharacter, bool isRetrigger,
        CancellationToken cancellationToken) =>
        ClientFor(document) is { } client
            ? client.SignatureHelpAsync(document, offset, triggerCharacter, isRetrigger, cancellationToken)
            : Task.FromResult<SignatureHelp?>(null);

    public async Task<IReadOnlyList<SourceLocation>> GetDefinitionsAsync(IEditorDocument document, int offset, CancellationToken cancellationToken) =>
        ClientFor(document) is { } client
            ? await client.DefinitionAsync(document, offset, cancellationToken)
            : Array.Empty<SourceLocation>();

    /// <summary>
    /// An item without a text edit (the SCSS server's "@include" inside a rule) replaces only the word
    /// after the caret's "@", "$" or "#", which is already typed: the item must not bring it a second time,
    /// and the prefix is matched against the rest ("inc" against "include").
    /// </summary>
    public static CodeCompletionItem WithoutTypedSigil(CodeCompletionItem item, string textBeforeWord)
    {
        if (textBeforeWord.Length == 0)
        {
            return item;
        }

        var sigil = textBeforeWord[^1];
        if (sigil is not ('@' or '$' or '#') || !item.InsertText.StartsWith(sigil) || !item.MatchText.StartsWith(sigil))
        {
            return item;
        }

        return item with { InsertText = item.InsertText[1..], FilterText = item.MatchText[1..] };
    }

    public async Task<IReadOnlyList<CodeCompletionItem>> GetCompletionsAsync(CodeCompletionRequest request, CancellationToken cancellationToken)
    {
        if (!_documents.TryGetValue(request.Document, out var entry) || entry.Client is not { } client
            || (request.Context.InComment && !request.Explicit))
        {
            return Array.Empty<CodeCompletionItem>();
        }

        var completions = await client.CompletionAsync(request.Document, request.Offset, request.TriggerCharacter, cancellationToken);
        var document = request.Document;
        var result = new List<CodeCompletionItem>(completions.Count);
        _resolvable.Clear(); // only the latest list can be resolved
        foreach (var completion in completions)
        {
            var item = completion.Item;

            // The edit may start before the word we replace (e.g. at "$" or "@"): drop the part already typed.
            if (completion.EditStartLine is { } line && completion.EditStartCharacter is { } character)
            {
                var editStart = document.GetOffset(line, character);
                if (editStart < request.WordStart)
                {
                    var typed = document.GetText(editStart, request.WordStart - editStart);
                    if (item.InsertText.StartsWith(typed, StringComparison.Ordinal))
                    {
                        item = item with { InsertText = item.InsertText[typed.Length..] };
                    }

                    // "@media" is still shown, but matched against what comes after the typed "@".
                    if (item.MatchText.StartsWith(typed, StringComparison.Ordinal))
                    {
                        item = item with { FilterText = item.MatchText[typed.Length..] };
                    }
                }
            }
            else
            {
                item = WithoutTypedSigil(item, request.TextBeforeWord);
            }

            if (item.CommitCharacters is null && client.AllCommitCharacters is { } commit)
            {
                item = item with { CommitCharacters = commit };
            }

            if (client.HasCompletionResolve)
            {
                _resolvable[item] = (client, completion.Raw);
            }

            result.Add(item);
        }

        return result;
    }

    /// <summary>Items of the latest list the server can fill in on completionItem/resolve (by reference).</summary>
    private readonly Dictionary<CodeCompletionItem, (LspClient Client, System.Text.Json.JsonElement Raw)> _resolvable =
        new(ReferenceEqualityComparer.Instance);

    public async Task<CodeCompletionItem> ResolveAsync(CodeCompletionItem item, CancellationToken cancellationToken)
    {
        if (!_resolvable.TryGetValue(item, out var source))
        {
            return item;
        }

        var resolved = await source.Client.ResolveCompletionAsync(source.Raw, cancellationToken);
        item = item with
        {
            Documentation = resolved.Documentation ?? item.Documentation,
            AdditionalEdits = resolved.AdditionalEdits ?? item.AdditionalEdits,
        };
        return resolved.Detail is { } detail ? item with { Detail = LspMapping.FirstLine(detail), FullDetail = detail } : item;
    }

    // ---------- Installing ----------

    /// <summary>
    /// A file of a language whose server is missing was opened. The question is not asked right away:
    /// a restored session opens many files at once, so the missing servers are collected for a moment and
    /// asked about in one window. Files opened while that window is up go into the next one.
    /// </summary>
    private async Task OfferInstallAsync(ServerDefinition definition)
    {
        if (_settings.DeclinedServers.Contains(definition.Id) || !_offeredThisSession.Add(definition.Id))
        {
            return;
        }

        _pendingOffers.Add(definition);
        if (_offering)
        {
            return; // the running loop below picks it up
        }

        _offering = true;
        try
        {
            await Task.Delay(400); // let the other files of the session open first
            while (_pendingOffers.Count > 0 && !_disposed)
            {
                var batch = _pendingOffers.ToList();
                _pendingOffers.Clear();
                await InstallAsync(batch, askFirst: true);
            }
        }
        finally
        {
            _offering = false;
        }
    }

    /// <summary>Installs one server (palette command, plugins page); asks first only when <paramref name="askFirst"/>.</summary>
    /// <param name="fromUser">The user pressed "install": the window still shows what will be downloaded, without "don't ask again".</param>
    public Task InstallAsync(ServerDefinition definition, bool askFirst, bool fromUser = false) =>
        InstallAsync(new[] { definition }, askFirst, fromUser);

    /// <summary>
    /// Asks once for all the given servers (unless started by the user), downloads the IDE's Node.js when
    /// one of them needs it, installs them one after another into their plugins' folders, then attaches
    /// the open files.
    /// </summary>
    public async Task InstallAsync(IReadOnlyList<ServerDefinition> requested, bool askFirst, bool fromUser = false)
    {
        // A server already being offered or installed (the strip shown when its file opened): this call waits for that
        // one instead of returning at once — F5 of a debugger that runs from the server goes on once it is there.
        var waiting = requested.Where(d => _installTasks.ContainsKey(d.Id)).Select(d => _installTasks[d.Id]).Distinct().ToList();
        var definitions = requested.Where(d => _installing.Add(d.Id)).ToList();
        if (definitions.Count > 0)
        {
            var task = InstallClaimedAsync(definitions, askFirst, fromUser);
            foreach (var definition in definitions)
            {
                _installTasks[definition.Id] = task;
            }

            waiting.Add(task);
        }

        await Task.WhenAll(waiting);
    }

    /// <summary>In-flight installs by server id (with <see cref="_installing"/>).</summary>
    private readonly Dictionary<string, Task> _installTasks = new();

    private async Task InstallClaimedAsync(List<ServerDefinition> definitions, bool askFirst, bool fromUser)
    {
        var claimed = definitions.ToList();
        try
        {
            // .NET servers without the .NET SDK cannot be installed: say so once and leave them out.
            var withoutDotnet = definitions.Where(d => d.DotnetTool is not null && ServerInstaller.FindDotnet() is null).ToList();
            if (withoutDotnet.Count > 0)
            {
                var names = string.Join(", ", withoutDotnet.Select(d => d.Name));
                // Not awaited: the strip stays until the user reacts, the other servers go on.
                _ = _host.ShowBannerAsync("lsp-dotnet",
                        L.T("lsp.noDotnet", "Hints for {0}: the server runs on the .NET SDK, which was not found. Word and snippet completion work meanwhile.", names),
                        new[] { L.T("lsp.openDotnet", "Open dot.net") },
                        L.T("lsp.noDotnet.details.1", "Put .NET SDK 10 into the IDE's folder — Settings → Tools (no administrator rights, visible only to the IDE) —") +
                        L.T("lsp.noDotnet.details.2", "or use the installer from dot.net, then open the C# file again."))
                    .ContinueWith(t =>
                    {
                        if (t.Result == 0)
                        {
                            OpenUrl("https://dot.net/");
                        }
                    }, TaskScheduler.FromCurrentSynchronizationContext());

                definitions = definitions.Except(withoutDotnet).ToList();
                if (definitions.Count == 0)
                {
                    return;
                }
            }

            // A ready-made server that is not published for this system: say so and leave it out.
            var unsupported = definitions.Where(d => d.Archive is { } a && a.ForThisMachine() is null).ToList();
            if (unsupported.Count > 0)
            {
                _host.SetStatus(L.T("lsp.noPlatform", "The server {0} is not released for this system ({1})", string.Join(", ", unsupported.Select(d => d.Name)), ArchiveServer.PlatformKey() ?? L.T("lsp.unknownSystem", "unknown")));
                definitions = definitions.Except(unsupported).ToList();
                if (definitions.Count == 0)
                {
                    return;
                }
            }

            NodeRelease? nodeRelease = null;
            long? nodeSize = null;
            if (definitions.Any(d => d.NeedsNode) && !_installer.Node.IsInstalled)
            {
                try
                {
                    (nodeRelease, nodeSize) = await NodeRuntime.FindLatestAsync(Http, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _host.SetStatus(L.T("lsp.nodeVersionFailed", "Could not find out the Node.js version on nodejs.org: {0}", ex.Message));
                    return;
                }
            }

            // The user pressed "install" themselves (plugins page, palette, enabling the plugin): that is the
            // consent, nothing more is asked; what is downloaded is shown in the status bar.
            if (askFirst && !fromUser)
            {
                var anyOutdated = definitions.Any(_installer.IsOutdated);
                var answer = await _host.ShowBannerAsync("lsp-install", InstallOffer(definitions, nodeSize),
                    new[] { definitions.Count > 1 ? L.T("lsp.installAll", "Install All") : anyOutdated ? L.T("lsp.update", "Update") : L.T("lsp.install", "Install"), L.T("lsp.notNow", "Not Now"), L.T("lsp.dontAsk", "Don't Ask") },
                    InstallQuestion(definitions, nodeRelease, nodeSize));
                if (answer == 2)
                {
                    foreach (var definition in definitions)
                    {
                        _settings.DeclinedServers.Add(definition.Id);
                    }

                    _settings.Save();
                    _host.SetStatus(L.T("lsp.installLater", "Install later: Plugins → “Install Server” next to the language, or the command palette"));
                    return;
                }

                if (answer != 0)
                {
                    _host.SetStatus(L.T("lsp.notInstalled", "Servers are not installed · they can be installed on the Plugins page or from the command palette"));
                    return;
                }
            }

            if (nodeRelease is not null)
            {
                _host.SetStatus(L.T("lsp.downloadingNode", "Downloading Node.js {0} for the language servers…", nodeRelease.Version));
                var nodeError = await _installer.Node.InstallAsync(Http, nodeRelease, CancellationToken.None);
                if (nodeError is not null)
                {
                    _host.SetStatus(L.T("lsp.nodeFailed", "Node.js was not installed: {0}", nodeError));
                    return;
                }
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var done = new List<string>();
            var failed = new List<string>();
            foreach (var definition in definitions)
            {
                if (_disposed)
                {
                    return;
                }

                // Only the IDE's Node.js was missing: the server itself is already in place.
                string? error = null;
                if (!_installer.IsInstalled(definition))
                {
                    _host.SetStatus(L.T("lsp.installing", "{0}: installing the language server ({1})…", definition.Name, definition.StoreKind switch { "npm" => "npm", "archive" => L.T("lsp.kind.archive", "archive"), _ => "dotnet tool" }));
                    error = await _installer.InstallAsync(definition, CancellationToken.None);
                }

                if (error is not null)
                {
                    failed.Add($"{definition.Name} ({error})");
                    continue;
                }

                done.Add(definition.Name);
                _settings.DeclinedServers.Remove(definition.Id);
                foreach (var document in _host.Editor.OpenDocuments.Where(d => definition.Languages.Contains(d.LanguageId)).ToList())
                {
                    if (!_documents.ContainsKey(document))
                    {
                        OnDocumentOpened(document);
                    }
                }
            }

            _settings.Save();
            ServersChanged?.Invoke();
            var summary = done.Count > 0 ? L.T("lsp.installed", "Servers installed: {0} · {1:0} s", string.Join(", ", done), clock.Elapsed.TotalSeconds) : "";
            if (failed.Count > 0)
            {
                summary += (summary.Length > 0 ? " · " : "") + L.T("lsp.installFailed", "failed: {0}", string.Join("; ", failed));
            }

            _host.SetStatus(summary);
        }
        finally
        {
            foreach (var definition in claimed)
            {
                _installing.Remove(definition.Id);
                _installTasks.Remove(definition.Id);
            }
        }
    }

    /// <summary>The server and what it runs on (the IDE's Node.js for npm servers) are in place.</summary>
    private bool IsReady(ServerDefinition definition) =>
        (_installer.IsInstalled(definition) && (!definition.NeedsNode || _installer.Node.IsInstalled)) || HasCompilerServer(definition);

    // ---------- The C/C++ compiler ----------

    /// <summary>
    /// Asks the IDE which C/C++ compiler is in use (servers with <see cref="ServerDefinition.Compilers"/> start
    /// for it). Null: the IDE does not tell, those servers start as usual.
    /// </summary>
    public Func<Task<CompilerContext?>>? CompilerProvider { get; set; }

    private Task<CompilerContext?>? _compiler;

    /// <summary>The compiler in use, asked once until <see cref="CompilerMayHaveChangedAsync"/>.</summary>
    private Task<CompilerContext?> CompilerAsync() => _compiler ??= AskCompilerAsync();

    private async Task<CompilerContext?> AskCompilerAsync()
    {
        try
        {
            return CompilerProvider is { } provider ? await provider() : null;
        }
        catch (Exception)
        {
            return null; // the server starts without the compiler's environment rather than not at all
        }
    }

    /// <summary>The compiler, once known, has its own copy of the server: nothing needs downloading.</summary>
    private bool HasCompilerServer(ServerDefinition definition) =>
        definition.UsesCompiler && _compiler is { IsCompletedSuccessfully: true } known
                                && definition.LaunchWith(known.Result, File.Exists)?.Program is not null;

    /// <summary>
    /// The file needs a server that depends on the compiler and is not downloaded: the compiler may have
    /// its own copy, so it is asked first, and only then the download is offered.
    /// </summary>
    private async Task OpenWhenCompilerKnownAsync(IEditorDocument document)
    {
        await CompilerAsync();
        if (!_disposed && !_documents.ContainsKey(document) && _host.Editor.OpenDocuments.Contains(document))
        {
            OnDocumentOpened(document);
        }
    }

    /// <summary>
    /// The default compiler was changed or one was installed or removed: servers started for another compiler
    /// are restarted, and files that waited for a server get one if the new compiler has it.
    /// </summary>
    public async Task CompilerMayHaveChangedAsync()
    {
        if (_disposed || !_definitions.Any(d => d.UsesCompiler))
        {
            _compiler = null;
            return;
        }

        var before = _compiler;
        _compiler = null;
        var now = await CompilerAsync();
        if (_disposed || before is null)
        {
            return;
        }

        foreach (var entry in _servers.Values.Where(s => s.Definition.UsesCompiler).ToList())
        {
            if (now is null ? entry.Compiler is null : now.SameAs(entry.Compiler))
            {
                continue;
            }

            var documents = entry.Documents.ToList();
            StopServer(entry);
            _host.SetStatus(L.T("lsp.compilerChanged", "{0}: the compiler changed, restarting the language server", entry.Definition.Name));
            foreach (var document in documents.Where(d => _host.Editor.OpenDocuments.Contains(d)))
            {
                OnDocumentOpened(document);
            }
        }

        foreach (var document in _host.Editor.OpenDocuments.Where(d => !_documents.ContainsKey(d) && DefinitionFor(d) is { UsesCompiler: true }).ToList())
        {
            OnDocumentOpened(document);
        }
    }

    /// <summary>Installed (files in the plugin's folder, the packages the plugin asks for), for the plugins page.</summary>
    public bool IsInstalled(ServerDefinition definition) => _installer.IsInstalled(definition);

    /// <summary>A server was installed or removed (the plugins page shows it).</summary>
    public event Action? ServersChanged;

    /// <summary>What exactly will be downloaded and where, so the user can decide.</summary>
    /// <summary>One line for the strip: "Подсказки C# и Markdown: нужны языковые серверы (≈ 60 МБ)".</summary>
    private string InstallOffer(IReadOnlyList<ServerDefinition> definitions, long? nodeSize)
    {
        var names = definitions.Select(d => d.Name).ToList();
        var list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + L.T("lsp.and", " and ") + names[^1];
        var missing = definitions.Where(d => !_installer.IsInstalled(d)).ToList();
        var what = missing.Count == 0 ? L.T("lsp.needs.node", "Node.js is needed for the language servers")
            : missing.Count == 1 && _installer.IsOutdated(missing[0]) ? L.T("lsp.needs.update", "the language server needs an update")
            : missing.Count == 1 ? L.T("lsp.needs.server", "a language server is needed") : L.T("lsp.needs.servers", "language servers are needed");

        // Only archives and Node.js know their size; npm and .NET packages are counted when downloaded.
        long known = (nodeSize ?? 0) + missing
            .Where(d => !_installer.IsInStore(d))
            .Sum(d => d.Archive?.ForThisMachine()?.Size ?? 0);
        var size = known > 0 ? L.T("lsp.size", " (≈ {0:0} MB)", known / 1024.0 / 1024.0) : "";
        return L.T("lsp.banner", "Hints for {0}: {1}{2}. Nothing is installed into the system.", list, what, size);
    }

    private string InstallQuestion(IReadOnlyList<ServerDefinition> definitions, NodeRelease? nodeRelease, long? nodeSize)
    {
        var text = new System.Text.StringBuilder();
        var missing = definitions.Where(d => !_installer.IsInstalled(d)).ToList();
        if (missing.Count == 0)
        {
            text.Append(L.T("lsp.details.node", "The language servers run on the IDE's own Node.js, and it is not there yet."));
        }
        else if (missing.Count == 1 && _installer.IsOutdated(missing[0]))
        {
            text.Append(L.T("lsp.details.update", "The language server needs an update: the language plugin now uses {0}.", missing[0].PackageList));
        }
        else
        {
            text.Append(missing.Count == 1
                ? L.T("lsp.details.one", "Hints, completion and error checking need a language server.")
                : L.T("lsp.details.many", "Hints, completion and error checking in the open files need language servers ({0}).", missing.Count));
        }

        text.Append(L.T("lsp.details.download", "\n\nTo be downloaded:"));
        foreach (var definition in missing)
        {
            if (_installer.IsInStore(definition))
            {
                text.Append(L.T("lsp.details.shared", "\n• {0}: {1} — already downloaded for another plugin, the same copy is used", definition.Name, definition.PackageList));
                continue;
            }

            text.Append(definition.StoreKind switch
            {
                "npm" => L.T("lsp.details.npm", "\n• {0}: npm packages {1}", definition.Name, definition.PackageList),
                "archive" => $"\n• {definition.Name}: {ArchiveLine(definition.Archive!)}",
                _ => L.T("lsp.details.dotnetTool", "\n• {0}: .NET tool {1}, installed with dotnet tool", definition.Name, definition.PackageList),
            });
        }

        if (nodeRelease is not null)
        {
            var size = nodeSize is { } bytes ? L.T("lsp.details.nodeSize", ", {0:0} MB", bytes / 1024.0 / 1024.0) : "";
            text.Append(L.T("lsp.details.nodeItem", "\n• Node.js {0} from nodejs.org{1}, verified with SHA-256 — once, shared by the language plugins", nodeRelease.Version, size));
        }

        text.Append(L.T("lsp.details.store", "\n\nIdentical packages are kept once for all plugins: {0}", Path.GetDirectoryName(Path.GetDirectoryName(_installer.FolderOf(definitions[0])))));
        foreach (var notice in missing.Select(d => d.Notice).Where(n => !string.IsNullOrEmpty(n)))
        {
            text.Append("\n\n").Append(notice);
        }

        text.Append(L.T("lsp.details.footer", "\n\nNothing is installed into the system. Disable the plugin — the server stops; the server can be removed on the Plugins page."));
        return text.ToString();
    }

    /// <summary>"clangd 23.1.0 — clangd-windows-23.1.0.zip с github.com, 28 МБ, проверяется по SHA-256".</summary>
    public static string ArchiveLine(ArchiveServer archive)
    {
        var download = archive.ForThisMachine();
        if (download is null)
        {
            return $"{archive.Package} {archive.Version}";
        }

        var uri = Uri.TryCreate(download.Url, UriKind.Absolute, out var parsed) ? parsed : null;
        var file = uri is null ? download.Url : Path.GetFileName(uri.AbsolutePath);
        var size = download.Size > 0 ? L.T("lsp.details.nodeSize", ", {0:0} MB", download.Size / 1024.0 / 1024.0) : "";
        return L.T("lsp.details.archive", "{0} {1} — {2} from {3}{4}, verified with SHA-256", archive.Package, archive.Version, file, uri?.Host ?? "?", size);
    }

    /// <summary>Stops the server and deletes its files from the plugin's folder (after asking).</summary>
    public async Task UninstallAsync(ServerDefinition definition)
    {
        if (!_installer.IsInstalled(definition) && !_installer.IsOutdated(definition))
        {
            _host.SetStatus(L.T("lsp.serverNotInstalled", "{0}: the server is not installed", definition.Name));
            return;
        }

        var others = _installer.OtherUsersOf(definition);
        var what = others.Count > 0
            ? L.T("lsp.remove.shared", "The files of {0} stay: {1} still use them. The plugin data {2} will be deleted.", definition.PackageList, string.Join(", ", others), _installer.DataFolderOf(definition))
            : L.T("lsp.remove.all", "{0} and the plugin data {1} will be deleted.", _installer.FolderOf(definition), _installer.DataFolderOf(definition));
        var answer = await new ConfirmDialog(L.T("lsp.remove.title", "Remove the server {0}?", definition.Name),
                what + L.T("lsp.remove.hintsOff", " Language hints stay off until the server is installed again."),
                saveText: L.T("lsp.remove.button", "Remove"), discardText: null)
            .ShowDialog<ConfirmResult>(_host.Window);
        if (answer != ConfirmResult.Save)
        {
            return;
        }

        StopServersOf(definition);
        await Task.Delay(500); // the process lets go of its files
        var error = _installer.Uninstall(definition);
        _host.SetStatus(error is null ? L.T("lsp.removed", "{0}: the server is removed", definition.Name) : L.T("lsp.removeFailed", "{0}: could not remove: {1}", definition.Name, error));
        ServersChanged?.Invoke();
    }

    private static void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // no browser: nothing to do
        }
    }

    private static string LastLine(string text) => text.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";

    private sealed class ServerEntry
    {
        public ServerEntry(string key, ServerDefinition definition, string root)
        {
            Key = key;
            Definition = definition;
            Root = root;
        }

        public string Key { get; }
        public ServerDefinition Definition { get; }
        public string Root { get; }
        public LspClient? Client { get; set; }

        /// <summary>The compiler the server was started for (servers that use one), null otherwise.</summary>
        public CompilerContext? Compiler { get; set; }

        public HashSet<IEditorDocument> Documents { get; } = new();
        public HashSet<IEditorDocument> Opened { get; } = new();

        /// <summary>The client once the server is up (null if it failed to start).</summary>
        public TaskCompletionSource<LspClient?> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DateTime LastUsed { get; set; } = DateTime.UtcNow;
    }
}
