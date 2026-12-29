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
using Atoll.Core.Rpc;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace Atoll.Languages.Lsp;

/// <summary>
/// One running language server: the initialize handshake, document sync (full or incremental,
/// as the server asks), completion and diagnostics. Events are raised on the UI thread.
/// </summary>
public sealed class LspClient : IDisposable
{
    private readonly RpcConnection _connection;
    private readonly Func<string?, object?> _settings;
    private int _syncKind = 1; // 0 none, 1 full, 2 incremental
    private bool _stopping;
    private readonly ServerDefinition? _definition;
    private readonly HashSet<string> _told = new(StringComparer.Ordinal);

    private LspClient(RpcConnection connection, string name, Func<string?, object?> settings, ServerDefinition? definition)
    {
        _definition = definition;
        _connection = connection;
        _settings = settings;
        Name = name;
        connection.NotificationReceived += OnNotification;
        connection.RequestHandler = OnServerRequest;
        connection.Exited += () => Dispatcher.UIThread.Post(() =>
        {
            if (!_stopping)
            {
                Exited?.Invoke(this);
            }
        });
    }

    public string Name { get; }

    /// <summary>Characters after which the server wants to be asked for completion (e.g. ".").</summary>
    public IReadOnlyCollection<char> TriggerCharacters { get; private set; } = Array.Empty<char>();

    public bool HasHover { get; private set; }

    public bool HasCompletion { get; private set; }

    /// <summary>The server can fill in an item's details on completionItem/resolve.</summary>
    public bool HasCompletionResolve { get; private set; }

    /// <summary>Commit characters for every item that does not name its own, or null.</summary>
    public string? AllCommitCharacters { get; private set; }

    public bool HasDefinition { get; private set; }

    public bool HasFormatting { get; private set; }
    public bool HasRangeFormatting { get; private set; }
    public bool HasRename { get; private set; }

    /// <summary>The server gives the edits a moved file needs.</summary>
    public bool HasMoveEdits { get; private set; }

    public bool HasPrepareRename { get; private set; }
    public bool HasReferences { get; private set; }
    public bool HasImplementation { get; private set; }
    public bool HasTypeDefinition { get; private set; }
    public bool HasDocumentSymbols { get; private set; }
    public bool HasWorkspaceSymbols { get; private set; }
    public bool HasHighlights { get; private set; }
    public bool HasFolding { get; private set; }
    public bool HasCodeActions { get; private set; }

    public bool HasInlayHints { get; private set; }

    /// <summary>What the numbers of the server's semantic tokens mean, or null when it has none.</summary>
    internal SemanticLegend? Semantics { get; private set; }

    public bool HasCodeActionResolve { get; private set; }

    /// <summary>
    /// A question from the server (window/showMessageRequest): message, its type (1 error, 2 warning,
    /// 3 info) and the buttons; returns the chosen button or null. Set by the owner. UI thread.
    /// </summary>
    public Func<string, int, IReadOnlyList<string>, Task<string?>>? AskUser { get; set; }

    /// <summary>Applies edits the server asks for (workspace/applyEdit); set by the owner. UI thread.</summary>
    public Func<WorkspaceEdit, Task<bool>>? ApplyEdit { get; set; }

    private static readonly int[] SymbolKinds = Enumerable.Range(1, 26).ToArray();

    public bool HasSignatureHelp { get; private set; }

    /// <summary>Characters that open parameter hints, e.g. '(' and ','.</summary>
    public IReadOnlyCollection<char> SignatureTriggerCharacters { get; private set; } = Array.Empty<char>();

    public IReadOnlyCollection<char> SignatureRetriggerCharacters { get; private set; } = Array.Empty<char>();

    /// <summary>A message of the plugin for the user, in answer to a request of the server (<see cref="ServerAnswer"/>). UI thread.</summary>
    public event Action<string>? Told;

    /// <summary>The server wants to be asked for the problems of the open files again. UI thread.</summary>
    public event Action? DiagnosticsOutdated;

    /// <summary>What the server said about names is out of date, for any file. UI thread.</summary>
    public event Action? FeaturesOutdated;

    /// <summary>Diagnostics for a document URI (replace the previous ones). UI thread.</summary>
    public event Action<string, List<LspDiagnostic>>? Diagnostics;

    /// <summary>The server stopped on its own (crash). UI thread.</summary>
    public event Action<LspClient>? Exited;

    public string StderrTail => _connection.StderrTail;

    /// <param name="settings">Answer to one workspace/configuration item by its section (null: the server's defaults).</param>
    public static async Task<LspClient> StartAsync(string name, string fileName, IEnumerable<string> arguments,
        string rootPath, object? initializationOptions, Func<string?, object?> settings, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null, ServerDefinition? definition = null)
    {
        var connection = RpcConnection.Start(fileName, arguments, rootPath, environment);
        connection.StoppedMessage = L.T("lsp.stopped", "the language server stopped");
        return await ConnectAsync(name, connection, rootPath, initializationOptions, settings, cancellationToken, definition);
    }

    /// <summary>Starts talking to a server that already runs behind the connection.</summary>
    internal static async Task<LspClient> ConnectAsync(string name, RpcConnection connection, string rootPath, object? initializationOptions,
        Func<string?, object?> settings, CancellationToken cancellationToken, ServerDefinition? definition = null)
    {
        var client = new LspClient(connection, name, settings, definition);
        try
        {
            await client.InitializeAsync(rootPath, initializationOptions, cancellationToken);
            return client;
        }
        catch
        {
            client._stopping = true;
            connection.Dispose();
            throw;
        }
    }

    private async Task InitializeAsync(string rootPath, object? initializationOptions, CancellationToken cancellationToken)
    {
        var rootUri = LspMapping.PathToUri(rootPath);
        var parameters = new
        {
            processId = Environment.ProcessId,
            clientInfo = new { name = "Atoll", version = "0.1" },
            rootPath,
            rootUri,
            workspaceFolders = new[] { new { uri = rootUri, name = Path.GetFileName(rootPath.TrimEnd('\\', '/')) } },
            initializationOptions,
            capabilities = new
            {
                textDocument = new
                {
                    synchronization = new { didSave = true, dynamicRegistration = false },
                    completion = new
                    {
                        contextSupport = true,
                        completionItem = new
                        {
                            snippetSupport = true,
                            labelDetailsSupport = true,
                            documentationFormat = new[] { "markdown", "plaintext" },
                            preselectSupport = true,
                            // What may be left out of the list and asked for when an item is selected.
                            resolveSupport = new { properties = new[] { "documentation", "detail", "additionalTextEdits" } },
                        },
                    },
                    publishDiagnostics = new { relatedInformation = false, tagSupport = new { valueSet = new[] { 1, 2 } } },
                    semanticTokens = new
                    {
                        requests = new { full = true, range = true },
                        tokenTypes = SemanticLegend.StandardTypes,
                        tokenModifiers = SemanticLegend.StandardModifiers,
                        formats = new[] { "relative" },
                        overlappingTokenSupport = false,
                        multilineTokenSupport = false,
                        augmentsSyntaxTokens = true,
                    },
                    hover = new { contentFormat = new[] { "markdown", "plaintext" } },
                    signatureHelp = new
                    {
                        contextSupport = true,
                        signatureInformation = new
                        {
                            documentationFormat = new[] { "markdown", "plaintext" },
                            parameterInformation = new { labelOffsetSupport = true },
                            activeParameterSupport = true,
                        },
                    },
                    inlayHint = new { dynamicRegistration = false },
                    definition = new { linkSupport = true },
                    implementation = new { linkSupport = true },
                    typeDefinition = new { linkSupport = true },
                    references = new { },
                    formatting = new { },
                    rangeFormatting = new { },
                    rename = new { prepareSupport = true },
                    documentSymbol = new { hierarchicalDocumentSymbolSupport = true, symbolKind = new { valueSet = SymbolKinds } },
                    documentHighlight = new { },
                    foldingRange = new { lineFoldingOnly = true, rangeLimit = 5000 },
                    codeAction = new
                    {
                        codeActionLiteralSupport = new
                        {
                            codeActionKind = new
                            {
                                valueSet = new[]
                                {
                                    "", "quickfix", "refactor", "refactor.extract", "refactor.inline", "refactor.rewrite",
                                    "source", "source.organizeImports", "source.fixAll",
                                },
                            },
                        },
                        isPreferredSupport = true,
                        disabledSupport = true,
                        dataSupport = true,
                        resolveSupport = new { properties = new[] { "edit" } },
                    },
                },
                workspace = new
                {
                    configuration = true,
                    workspaceFolders = true,
                    applyEdit = true,
                    workspaceEdit = new { documentChanges = true },
                    symbol = new { symbolKind = new { valueSet = SymbolKinds } },
                    executeCommand = new { },
                    fileOperations = new { willRename = true },
                    semanticTokens = new { refreshSupport = true },
                    inlayHint = new { refreshSupport = true },
                },
            },
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var result = await _connection.RequestAsync("initialize", parameters, timeout.Token);

        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("capabilities", out var capabilities))
        {
            if (capabilities.TryGetProperty("textDocumentSync", out var sync))
            {
                _syncKind = sync.ValueKind switch
                {
                    JsonValueKind.Number => sync.GetInt32(),
                    JsonValueKind.Object when sync.TryGetProperty("change", out var change) && change.ValueKind == JsonValueKind.Number
                        => change.GetInt32(),
                    _ => 1,
                };
            }

            HasHover = IsEnabled(capabilities, "hoverProvider");
            HasFormatting = IsEnabled(capabilities, "documentFormattingProvider");
            HasRangeFormatting = IsEnabled(capabilities, "documentRangeFormattingProvider");
            if (_definition is { Formats: true } && !HasFormatting && !HasRangeFormatting)
            {
                HasFormatting = HasRangeFormatting = true; // Biome announces it later, once it has read the project's config
            }

            HasRename = IsEnabled(capabilities, "renameProvider");
            HasMoveEdits = capabilities.TryGetProperty("workspace", out var workspace) && workspace.ValueKind == JsonValueKind.Object
                           && workspace.TryGetProperty("fileOperations", out var operations) && operations.ValueKind == JsonValueKind.Object
                           && IsEnabled(operations, "willRename");
            HasPrepareRename = capabilities.TryGetProperty("renameProvider", out var rename) && rename.ValueKind == JsonValueKind.Object
                               && rename.TryGetProperty("prepareProvider", out var prepare) && prepare.ValueKind == JsonValueKind.True;
            HasReferences = IsEnabled(capabilities, "referencesProvider");
            HasImplementation = IsEnabled(capabilities, "implementationProvider");
            HasTypeDefinition = IsEnabled(capabilities, "typeDefinitionProvider");
            HasDocumentSymbols = IsEnabled(capabilities, "documentSymbolProvider");
            HasWorkspaceSymbols = IsEnabled(capabilities, "workspaceSymbolProvider");
            HasHighlights = IsEnabled(capabilities, "documentHighlightProvider");
            HasFolding = IsEnabled(capabilities, "foldingRangeProvider");
            HasCodeActions = IsEnabled(capabilities, "codeActionProvider");
            HasCodeActionResolve = capabilities.TryGetProperty("codeActionProvider", out var actions) && actions.ValueKind == JsonValueKind.Object
                                   && actions.TryGetProperty("resolveProvider", out var resolveActions) && resolveActions.ValueKind == JsonValueKind.True;
            HasDefinition = IsEnabled(capabilities, "definitionProvider");
            Semantics = SemanticLegend.Read(capabilities);
            HasInlayHints = IsEnabled(capabilities, "inlayHintProvider");
            if (capabilities.TryGetProperty("signatureHelpProvider", out var signature) && signature.ValueKind == JsonValueKind.Object)
            {
                HasSignatureHelp = true;
                SignatureTriggerCharacters = Chars(signature, "triggerCharacters");
                SignatureRetriggerCharacters = Chars(signature, "retriggerCharacters");
            }

            if (capabilities.TryGetProperty("completionProvider", out var completion) && completion.ValueKind == JsonValueKind.Object)
            {
                HasCompletion = true;
                if (completion.TryGetProperty("triggerCharacters", out var triggers) && triggers.ValueKind == JsonValueKind.Array)
                {
                    TriggerCharacters = triggers.EnumerateArray()
                        .Select(t => t.GetString())
                        .Where(t => t is { Length: 1 })
                        .Select(t => t![0])
                        .ToArray();
                }

                HasCompletionResolve = completion.TryGetProperty("resolveProvider", out var resolve) && resolve.ValueKind == JsonValueKind.True;
                AllCommitCharacters = LspMapping.CommitCharacters(completion, "allCommitCharacters");
            }
        }

        _connection.Notify("initialized", new { });

        // Servers that do not ask (workspace/configuration) take their settings from this notification.
        if (_settings(null) is { } all)
        {
            _connection.Notify("workspace/didChangeConfiguration", new { settings = all });
        }
    }

    /// <summary>The settings changed: the server asks again (workspace/configuration) or takes them from the notification.</summary>
    public void SettingsChanged()
    {
        if (!_stopping)
        {
            _connection.Notify("workspace/didChangeConfiguration", new { settings = _settings(null) ?? new { } });
        }
    }

    /// <summary>A capability given as true or as an options object.</summary>
    private static bool IsEnabled(JsonElement capabilities, string name) =>
        capabilities.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.Object;

    private static IReadOnlyCollection<char> Chars(JsonElement options, string name) =>
        options.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(t => t.GetString()).Where(t => t is { Length: 1 }).Select(t => t![0]).ToArray()
            : Array.Empty<char>();

    // ---------- Documents ----------

    public void DidOpen(IEditorDocument document) =>
        _connection.Notify("textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = LspMapping.PathToUri(document.FilePath),
                languageId = document.LanguageId,
                version = document.Version,
                text = document.GetText(),
            },
        });

    public void DidChange(IEditorDocument document, DocumentChange change)
    {
        if (_syncKind == 0)
        {
            return;
        }

        object contentChange = _syncKind == 2
            ? new
            {
                range = new
                {
                    start = new { line = change.StartLine, character = change.StartCharacter },
                    end = new { line = change.EndLine, character = change.EndCharacter },
                },
                text = change.InsertedText,
            }
            : new { text = document.GetText() };

        _connection.Notify("textDocument/didChange", new
        {
            textDocument = new { uri = LspMapping.PathToUri(document.FilePath), version = document.Version },
            contentChanges = new[] { contentChange },
        });
    }

    public void DidSave(string path) =>
        _connection.Notify("textDocument/didSave", new { textDocument = new { uri = LspMapping.PathToUri(path) } });

    /// <summary>A file the server reads by itself (its config) was saved.</summary>
    public void WatchedFileChanged(string path) =>
        _connection.Notify("workspace/didChangeWatchedFiles", new { changes = new[] { new { uri = LspMapping.PathToUri(path), type = 2 } } });

    /// <summary>The problems of a document, for a server that is asked for them; null when it has no answer.</summary>
    public async Task<List<LspDiagnostic>?> PullDiagnosticsAsync(IEditorDocument document, CancellationToken cancellationToken)
    {
        var result = await _connection.RequestAsync("textDocument/diagnostic", new { textDocument = DocumentId(document) }, cancellationToken);
        return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? LspMapping.ToDiagnostics(items)
            : null;
    }

    public void DidClose(IEditorDocument document) =>
        _connection.Notify("textDocument/didClose", new { textDocument = new { uri = LspMapping.PathToUri(document.FilePath) } });

    // ---------- Requests ----------

    public async Task<List<LspCompletion>> CompletionAsync(IEditorDocument document, int offset, char? trigger,
        CancellationToken cancellationToken)
    {
        var (line, character) = document.GetPosition(offset);
        object context = trigger is { } c && TriggerCharacters.Contains(c)
            ? new { triggerKind = 2, triggerCharacter = c.ToString() }
            : new { triggerKind = 1 };

        var result = await _connection.RequestAsync("textDocument/completion", new
        {
            textDocument = new { uri = LspMapping.PathToUri(document.FilePath) },
            position = new { line, character },
            context,
        }, cancellationToken);

        return LspMapping.ToCompletions(result);
    }

    /// <summary>completionItem/resolve: the server fills in what it left out of the list (detail, documentation, auto-import edits).</summary>
    public async Task<LspResolved> ResolveCompletionAsync(JsonElement item, CancellationToken cancellationToken)
    {
        if (!HasCompletionResolve || item.ValueKind != JsonValueKind.Object)
        {
            return new LspResolved(null, null, null);
        }

        var result = await _connection.RequestAsync("completionItem/resolve", item, cancellationToken);
        return LspMapping.ToResolved(result);
    }

    public async Task<LspHover?> HoverAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (!HasHover)
        {
            return null;
        }

        var result = await _connection.RequestAsync("textDocument/hover", PositionParams(document, offset), cancellationToken);
        return LspMapping.ToHover(result);
    }

    public async Task<SignatureHelp?> SignatureHelpAsync(IEditorDocument document, int offset, char? trigger, bool isRetrigger,
        CancellationToken cancellationToken)
    {
        if (!HasSignatureHelp)
        {
            return null;
        }

        var (line, character) = document.GetPosition(offset);
        // triggerKind: 1 invoked (Ctrl+Shift+Space), 2 a trigger character, 3 the content changed.
        var triggerKind = trigger is not null ? 2 : isRetrigger ? 3 : 1;
        var result = await _connection.RequestAsync("textDocument/signatureHelp", new
        {
            textDocument = new { uri = LspMapping.PathToUri(document.FilePath) },
            position = new { line, character },
            context = new { triggerKind, triggerCharacter = trigger?.ToString(), isRetrigger },
        }, cancellationToken);
        return LspMapping.ToSignatureHelp(result);
    }

    public async Task<List<SourceLocation>> DefinitionAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (!HasDefinition)
        {
            return new List<SourceLocation>();
        }

        var result = await _connection.RequestAsync("textDocument/definition", PositionParams(document, offset), cancellationToken);
        return LspMapping.ToLocations(result);
    }

    // ---------- Formatting, rename, navigation, symbols, actions ----------

    private static object DocumentId(IEditorDocument document) => new { uri = LspMapping.PathToUri(document.FilePath) };

    private static object RangeOf(IEditorDocument document, int start, int end)
    {
        var (sl, sc) = document.GetPosition(start);
        var (el, ec) = document.GetPosition(end);
        return new { start = new { line = sl, character = sc }, end = new { line = el, character = ec } };
    }

    /// <summary>Server errors become messages for the user.</summary>
    private async Task<JsonElement> AskAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        try
        {
            return await _connection.RequestAsync(method, parameters, cancellationToken);
        }
        catch (RpcException ex) when (ex.Code != RpcException.RequestCancelled)
        {
            throw new LanguageFeatureException(ex.Message.Length > 0 ? ex.Message : L.T("lsp.failed", "the server could not do it ({0})", method));
        }
    }

    public async Task<List<FileTextEdit>?> FormatAsync(IEditorDocument document, (int Start, int End)? range, FormattingOptions options,
        CancellationToken cancellationToken)
    {
        var formatOptions = new { tabSize = options.TabSize, insertSpaces = options.InsertSpaces, trimTrailingWhitespace = true };
        JsonElement result;
        if (range is { } r && HasRangeFormatting)
        {
            result = await AskAsync("textDocument/rangeFormatting",
                new { textDocument = DocumentId(document), range = RangeOf(document, r.Start, r.End), options = formatOptions }, cancellationToken);
        }
        else if (HasFormatting)
        {
            result = await AskAsync("textDocument/formatting", new { textDocument = DocumentId(document), options = formatOptions }, cancellationToken);
        }
        else
        {
            return null;
        }

        if (_definition is { Additional: true } && result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null; // not a file this formatter takes: the next one is asked
        }

        return LspFeatureMapping.ToTextEdits(result, document.FilePath);
    }

    /// <summary>The rename target, or null when the server cannot prepare (then the word at the caret is used).</summary>
    public async Task<LspRenameTarget?> PrepareRenameAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (!HasPrepareRename)
        {
            return null;
        }

        var result = await AskAsync("textDocument/prepareRename", PositionParams(document, offset), cancellationToken);
        return LspFeatureMapping.ToRenameTarget(result) ?? throw new LanguageFeatureException(L.T("lsp.nothingToRename", "there is nothing to rename here"));
    }

    public async Task<WorkspaceEdit> RenameAsync(IEditorDocument document, int offset, string newName, CancellationToken cancellationToken)
    {
        var (line, character) = document.GetPosition(offset);
        var result = await AskAsync("textDocument/rename", new
        {
            textDocument = DocumentId(document),
            position = new { line, character },
            newName,
        }, cancellationToken);
        return LspFeatureMapping.ToWorkspaceEdit(result);
    }

    /// <summary>Asked for any file: the server's filters only spare it questions, for others it answers with nothing.</summary>
    public async Task<WorkspaceEdit> MoveEditsAsync(string from, string to, CancellationToken cancellationToken) =>
        LspFeatureMapping.ToWorkspaceEdit(await AskAsync("workspace/willRenameFiles", new
        {
            files = new[] { new { oldUri = LspMapping.PathToUri(from), newUri = LspMapping.PathToUri(to) } },
        }, cancellationToken));

    public async Task<List<SourceLocation>?> FindAsync(NavigationKind kind, IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        var (method, supported) = kind switch
        {
            NavigationKind.References => ("textDocument/references", HasReferences),
            NavigationKind.Implementation => ("textDocument/implementation", HasImplementation),
            _ => ("textDocument/typeDefinition", HasTypeDefinition),
        };
        if (!supported)
        {
            return null;
        }

        var (line, character) = document.GetPosition(offset);
        object parameters = kind == NavigationKind.References
            ? new { textDocument = DocumentId(document), position = new { line, character }, context = new { includeDeclaration = true } }
            : new { textDocument = DocumentId(document), position = new { line, character } };
        var result = await AskAsync(method, parameters, cancellationToken);
        return LspMapping.ToLocations(result);
    }

    public async Task<List<DocumentSymbolInfo>?> DocumentSymbolsAsync(IEditorDocument document, CancellationToken cancellationToken)
    {
        if (!HasDocumentSymbols)
        {
            return null;
        }

        var result = await AskAsync("textDocument/documentSymbol", new { textDocument = DocumentId(document) }, cancellationToken);
        return LspFeatureMapping.ToDocumentSymbols(result);
    }

    public async Task<List<WorkspaceSymbolInfo>?> WorkspaceSymbolsAsync(string query, CancellationToken cancellationToken)
    {
        if (!HasWorkspaceSymbols)
        {
            return null;
        }

        var result = await AskAsync("workspace/symbol", new { query }, cancellationToken);
        return LspFeatureMapping.ToWorkspaceSymbols(result);
    }

    public async Task<List<LspCodeAction>?> CodeActionsAsync(IEditorDocument document, int start, int end,
        IReadOnlyList<JsonElement> diagnostics, CancellationToken cancellationToken, string? only = null)
    {
        if (!HasCodeActions)
        {
            return null;
        }

        var result = await AskAsync("textDocument/codeAction", new
        {
            textDocument = DocumentId(document),
            range = RangeOf(document, start, end),
            context = only is null ? (object)new { diagnostics, triggerKind = 1 } : new { diagnostics, triggerKind = 1, only = new[] { only } },
        }, cancellationToken);
        return LspFeatureMapping.ToCodeActions(result);
    }

    /// <summary>codeAction/resolve: fills in the edit the server left out of the list.</summary>
    public async Task<JsonElement> ResolveCodeActionAsync(JsonElement action, CancellationToken cancellationToken) =>
        HasCodeActionResolve ? await AskAsync("codeAction/resolve", action, cancellationToken) : action;

    public async Task ExecuteCommandAsync(JsonElement command, CancellationToken cancellationToken)
    {
        var name = command.TryGetProperty("command", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        if (name is null)
        {
            return;
        }

        object parameters = command.TryGetProperty("arguments", out var arguments)
            ? new { command = name, arguments }
            : new { command = name };
        await AskAsync("workspace/executeCommand", parameters, cancellationToken);
    }

    public async Task<List<FoldingRangeInfo>?> FoldingRangesAsync(IEditorDocument document, CancellationToken cancellationToken)
    {
        if (!HasFolding)
        {
            return null;
        }

        var result = await AskAsync("textDocument/foldingRange", new { textDocument = DocumentId(document) }, cancellationToken);
        return LspFeatureMapping.ToFoldingRanges(result);
    }

    public async Task<List<(LspRange Range, bool IsWrite)>?> HighlightsAsync(IEditorDocument document, int offset, CancellationToken cancellationToken)
    {
        if (!HasHighlights)
        {
            return null;
        }

        var result = await AskAsync("textDocument/documentHighlight", PositionParams(document, offset), cancellationToken);
        return LspFeatureMapping.ToHighlights(result);
    }

    /// <summary>The names of the whole document; a server that only answers for a range (Roslyn) is asked for all of it.</summary>
    public async Task<IReadOnlyList<SemanticToken>?> SemanticTokensAsync(IEditorDocument document, CancellationToken cancellationToken)
    {
        if (Semantics is not { } legend)
        {
            return null;
        }

        var result = legend.Full
            ? await AskAsync("textDocument/semanticTokens/full", new { textDocument = DocumentId(document) }, cancellationToken)
            : await AskAsync("textDocument/semanticTokens/range",
                new { textDocument = DocumentId(document), range = RangeOf(document, 0, document.Length) }, cancellationToken);
        return legend.ToTokens(result, document);
    }

    public async Task<IReadOnlyList<InlayHint>?> InlayHintsAsync(IEditorDocument document, int start, int end, CancellationToken cancellationToken)
    {
        if (!HasInlayHints)
        {
            return null;
        }

        var result = await AskAsync("textDocument/inlayHint",
            new { textDocument = DocumentId(document), range = RangeOf(document, start, end) }, cancellationToken);
        return LspFeatureMapping.ToInlayHints(result, document);
    }

    private static object PositionParams(IEditorDocument document, int offset)
    {
        var (line, character) = document.GetPosition(offset);
        return new
        {
            textDocument = new { uri = LspMapping.PathToUri(document.FilePath) },
            position = new { line, character },
        };
    }

    // ---------- Server → client ----------

    private void OnNotification(string method, JsonElement parameters)
    {
        if (method != "textDocument/publishDiagnostics" || parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("uri", out var uri) || uri.GetString() is not { } uriText)
        {
            return;
        }

        var diagnostics = parameters.TryGetProperty("diagnostics", out var list)
            ? LspMapping.ToDiagnostics(list)
            : new List<LspDiagnostic>();
        Dispatcher.UIThread.Post(() => Diagnostics?.Invoke(uriText, diagnostics));
    }

    private object? OnServerRequest(string method, JsonElement parameters)
    {
        // workspace/configuration: one entry per requested item, from the plugin's settings; null = "use your defaults".
        if (method == "workspace/configuration" && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            return items.EnumerateArray()
                .Select(item => _settings(item.ValueKind == JsonValueKind.Object && item.TryGetProperty("section", out var section)
                    ? section.GetString()
                    : null))
                .ToArray();
        }

        // workspace/applyEdit: a command (a code action, a refactoring) changes files through us.
        if (method == "workspace/applyEdit" && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("edit", out var edit))
        {
            var workspaceEdit = LspFeatureMapping.ToWorkspaceEdit(edit);
            var apply = ApplyEdit;
            if (apply is null)
            {
                return new { applied = false, failureReason = "the IDE cannot apply edits here" };
            }

            return Dispatcher.UIThread.InvokeAsync(() => apply(workspaceEdit))
                .ContinueWith(t => (object?)new { applied = t.IsCompletedSuccessfully && t.Result }, TaskScheduler.Default);
        }

        // window/showMessageRequest: the server asks the user (PowerShell's rename disclaimer, for example).
        if (method == "window/showMessageRequest" && parameters.ValueKind == JsonValueKind.Object && AskUser is { } ask)
        {
            var message = LspMapping.Str(parameters, "message") ?? "";
            var type = LspMapping.IntOf(parameters, "type") ?? 3;
            var titles = parameters.TryGetProperty("actions", out var actionList) && actionList.ValueKind == JsonValueKind.Array
                ? actionList.EnumerateArray().Select(a => LspMapping.Str(a, "title")).OfType<string>().ToList()
                : new List<string>();
            return Dispatcher.UIThread.InvokeAsync(() => ask(message, type, titles))
                .ContinueWith(t => t.IsCompletedSuccessfully && t.Result is { } chosen ? (object?)new { title = chosen } : null,
                    TaskScheduler.Default);
        }

        if (method == "workspace/diagnostic/refresh")
        {
            Dispatcher.UIThread.Post(() => DiagnosticsOutdated?.Invoke());
            return null;
        }

        if (method is "workspace/semanticTokens/refresh" or "workspace/inlayHint/refresh")
        {
            Dispatcher.UIThread.Post(() => FeaturesOutdated?.Invoke());
            return null;
        }

        if (_definition?.Answers.TryGetValue(method, out var answer) == true)
        {
            bool first;
            lock (_told)
            {
                first = _told.Add(method);
            }

            if (first && answer.Message is { } text)
            {
                Dispatcher.UIThread.Post(() => Told?.Invoke(text));
            }

            return answer.Result?.DeepClone();
        }

        // client/registerCapability, window/workDoneProgress/create...: null is fine.
        return null;
    }

    // ---------- Shutdown ----------

    /// <summary>Polite shutdown (shutdown request, exit notification), then the process is killed if needed.</summary>
    public async Task StopAsync()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _connection.RequestAsync("shutdown", null, timeout.Token);
            _connection.Notify("exit", null);
        }
        catch (Exception)
        {
            // Not answering: it is killed below.
        }

        await _connection.StopAsync(TimeSpan.FromSeconds(2));
    }

    public void Dispose()
    {
        _stopping = true;
        _connection.Dispose();
    }
}
