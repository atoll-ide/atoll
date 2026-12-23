using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentsPlugin.Acp;
using AgentsPlugin.Review;
using AgentsPlugin.Setup;
using Atoll.Core.Editing;
using Atoll.Core.Rpc;
using Atoll.Sdk;
using Avalonia.Threading;
using Atoll.Core.Localization;

namespace AgentsPlugin.Chat;

/// <summary>Where the chat is: what the panel shows instead of (or above) the conversation.</summary>
public enum ChatState
{
    /// <summary>No folder open: the agent works in a project folder.</summary>
    NoFolder,

    /// <summary>The open folder is not trusted: an agent runs commands in it (docs/SECURITY.md, S3).</summary>
    Untrusted,

    /// <summary>Something is not installed yet (the adapter, Node.js, Codex, Claude Code).</summary>
    NeedsSetup,

    Installing,
    Starting,

    /// <summary>The agent wants the user to sign in (Codex: with ChatGPT).</summary>
    NeedsSignIn,

    /// <summary>The agent works on the user's API key (Claude), and there is none yet or it was refused.</summary>
    NeedsApiKey,

    SigningIn,

    /// <summary>A conversation is open (a turn may be running).</summary>
    Ready,

    /// <summary>Something failed; <see cref="ChatController.Message"/> says what, the panel offers to try again.</summary>
    Error,
}

/// <summary>A question of the agent waiting for the user's choice.</summary>
public sealed class PendingPermission
{
    private readonly TaskCompletionSource<string?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PendingPermission(PermissionRequest request) => Request = request;

    public PermissionRequest Request { get; }

    internal Task<string?> Answer => _answer.Task;

    public bool IsAnswered => _answer.Task.IsCompleted;

    /// <summary>The chosen option id, or null to dismiss.</summary>
    public void Choose(string? optionId) => _answer.TrySetResult(optionId);
}

/// <summary>
/// The chat with one agent (Codex, Claude) for the open folder: gets the agent ready (install, sign in), keeps the
/// conversation, sends prompts with the attached file or selection, and answers what the agent asks of the
/// IDE. Lives on the UI thread; the agent's updates are posted to it.
/// </summary>
public sealed class ChatController : IAcpClientHost, IDisposable
{
    private readonly IIdeHost _host;
    private readonly IAgentSetup _setup;
    private readonly AgentConnection _connection;
    private readonly TurnReview? _review;
    private CancellationTokenSource? _turn;
    private bool _loading;

    /// <summary>The answer to "/status" is being read: its text goes to the limits, not into the conversation.</summary>
    private System.Text.StringBuilder? _status;
    private Task? _statusTask;
    private DateTime _limitsAt;
    private string? _sessionFolder;

    /// <param name="review">Snapshots around turns for the review of the agent's changes; null: no review.</param>
    /// <param name="mcp">The MCP servers passed to the agent at every session start; null: none.</param>
    /// <param name="history">The IDE's own list of conversations, for agents that do not list them; null: none.</param>
    public ChatController(IIdeHost host, IAgentSetup setup, TimeSpan idleTimeout, TurnReview? review = null, Mcp.McpSource? mcp = null,
        SessionIndex? history = null)
    {
        _host = host;
        _setup = setup;
        _review = review;
        Mcp = mcp;
        _history = history;
        _connection = new AgentConnection(StartAgent, "Atoll", typeof(ChatController).Assembly.GetName().Version?.ToString(3) ?? "1.0", idleTimeout);
        _connection.Started += client => client.Updated += (sessionId, update) => Dispatcher.UIThread.Post(() => OnUpdate(sessionId, update));
        _connection.Stopped += reason => Dispatcher.UIThread.Post(() => OnStopped(reason));
    }

    public ChatState State { get; private set; } = ChatState.NeedsSetup;

    /// <summary>The MCP servers given to the agent (the panel shows them); null: none.</summary>
    public Mcp.McpSource? Mcp { get; }

    private readonly SessionIndex? _history;

    /// <summary>
    /// The past conversations in the open folder, newest first, without the one on screen. Starts the agent to ask
    /// it (session/list) or reads the IDE's own list; empty when the agent cannot open a past conversation.
    /// </summary>
    public async Task<IReadOnlyList<SessionSummary>> ListHistoryAsync()
    {
        if (_host.RootFolder is not { } folder || !_host.IsTrusted(folder))
        {
            return [];
        }

        var client = await _connection.GetAsync();
        if (_connection.Info is not { CanLoadSession: true } info)
        {
            return [];
        }

        var list = info.CanListSessions ? await client.ListSessionsAsync(folder) : _history?.For(folder) ?? [];
        return list.Where(s => s.SessionId != Transcript?.SessionId).ToList();
    }

    /// <summary>Null while the agent has not started yet; then whether it can open past conversations at all.</summary>
    public bool? CanOpenHistory => _connection.Info?.CanLoadSession;

    /// <summary>Opens a past conversation in place of the current one: the agent replays it into a new transcript.</summary>
    public async Task OpenFromHistoryAsync(SessionSummary session)
    {
        if (_host.RootFolder is not { } folder)
        {
            return;
        }

        StopTurn();
        Set(ChatState.Starting, L.T("agents.history.opening", "Opening the conversation…"));
        try
        {
            var client = await _connection.GetAsync();
            // The transcript exists before the request: the agent replays the conversation as updates first, and
            // they go into it; the answer brings the modes and settings.
            var transcript = new Transcript(new SessionState(session.SessionId, [], null, []));
            Transcript = transcript;
            _sessionFolder = folder;
            TranscriptReplaced?.Invoke();
            var state = await client.LoadSessionAsync(session.SessionId, folder, McpServersFor(folder));
            transcript.SetSession(state);
            Set(ChatState.Ready, null);
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or IOException)
        {
            Transcript = null;
            TranscriptReplaced?.Invoke();
            Set(ChatState.Error, L.T("agents.history.openFailed", "The conversation did not open:") + " " + ex.Message);
        }
    }

    /// <summary>Removes a past conversation: from the agent when it can delete, and from the IDE's own list.</summary>
    public async Task DeleteFromHistoryAsync(SessionSummary session)
    {
        var client = await _connection.GetAsync();
        if (_connection.Info?.CanDeleteSessions == true)
        {
            await client.DeleteSessionAsync(session.SessionId);
        }

        _history?.Remove(session.SessionId);
    }

    private object[] McpServersFor(string folder) => Mcp?.ForSession(folder, _connection.Info) ?? [];

    /// <summary>A line for the panel: what failed, what is being installed…</summary>
    public string? Message { get; private set; }

    /// <summary>What is missing before the agent can run (sizes for the question), after <see cref="RefreshAsync"/>.</summary>
    public AgentSetupInfo? SetupState { get; private set; }

    /// <summary>The agent this chat talks to.</summary>
    public IAgentSetup Agent => _setup;

    public Transcript? Transcript { get; private set; }

    public bool IsTurnRunning => _turn is not null;

    /// <summary>What the agent said about itself, once it started.</summary>
    public InitializeResult? AgentInfo => _connection.Info;

    /// <summary>What is left of the user's plan (5 hours, week, credits), or null until known.</summary>
    public AgentLimits? Limits { get; private set; }

    /// <summary>When <see cref="Limits"/> were read.</summary>
    public DateTime LimitsAt => _limitsAt;

    /// <summary>The state, message or turn changed.</summary>
    public event Action? Changed;

    /// <summary>Another conversation is shown (a new chat, another folder).</summary>
    public event Action? TranscriptReplaced;

    public event Action<PendingPermission>? PermissionAsked;

    /// <summary>
    /// Checks what is installed and, when everything is there, opens a conversation for the open folder
    /// (starting the agent). Called when the panel is shown.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (State is ChatState.Installing or ChatState.Starting or ChatState.SigningIn)
        {
            return;
        }

        SetupState = await Task.Run(_setup.Inspect); // may ask a program its version
        if (!SetupState.IsReady)
        {
            Set(SetupState.NeedsApiKey ? ChatState.NeedsApiKey : ChatState.NeedsSetup, null);
            return;
        }

        if (_host.RootFolder is null)
        {
            Set(ChatState.NoFolder, null);
            return;
        }

        if (!_host.IsTrusted(_host.RootFolder))
        {
            Set(ChatState.Untrusted, null);
            return;
        }

        if (Transcript is not null && _sessionFolder == _host.RootFolder && State == ChatState.Ready)
        {
            return;
        }

        await OpenSessionAsync();
    }

    /// <summary>Installs what is missing (the user pressed "Установить").</summary>
    public async Task InstallAsync()
    {
        if (SetupState is null || State == ChatState.Installing)
        {
            return;
        }

        Set(ChatState.Installing, L.T("agents.preparing", "Preparing…"));
        var progress = new Progress<string>(line =>
        {
            Message = line;
            _host.SetStatus(L.T("agents.statusPrefix", "Agents:") + line);
            Changed?.Invoke();
        });
        string? error;
        try
        {
            error = await _setup.InstallAsync(progress, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = ex.Message;
        }

        if (error is not null)
        {
            _host.SetStatus(L.T("agents.statusPrefix", "Agents:") + error);
            Set(ChatState.Error, error);
            return;
        }

        _host.SetStatus(L.T("agents.ready", "Agents: {0} is ready", _setup.Name));
        State = ChatState.NeedsSetup; // lets RefreshAsync check again
        await RefreshAsync();
    }

    /// <summary>Signs in with the agent's own method (Codex: ChatGPT in the browser), then opens the conversation.</summary>
    public async Task SignInAsync()
    {
        if (!_setup.SignsInWithAgent)
        {
            Set(ChatState.NeedsApiKey, null); // Claude: only the API key, never claude.ai sign-in
            return;
        }

        var method = AgentInfo?.AuthMethods.FirstOrDefault(m => m.Id == "chat-gpt")
                     ?? AgentInfo?.AuthMethods.FirstOrDefault(m => m.Type == "agent");
        if (method is null)
        {
            Set(ChatState.Error, L.T("agents.noSignIn", "the agent offers no way to sign in"));
            return;
        }

        Set(ChatState.SigningIn, L.T("agents.signingIn.text", "Sign-in: {0}. Finish it in the browser…", method.Name));
        try
        {
            var client = await _connection.GetAsync();
            await client.AuthenticateAsync(method.Id);
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or IOException)
        {
            Set(ChatState.NeedsSignIn, L.T("agents.signIn.unfinished", "The sign-in was not finished:") + ex.Message);
            return;
        }

        await OpenSessionAsync();
    }

    /// <summary>The name of the sign-in method for the button ("ChatGPT").</summary>
    public string SignInName =>
        (AgentInfo?.AuthMethods.FirstOrDefault(m => m.Id == "chat-gpt") ?? AgentInfo?.AuthMethods.FirstOrDefault(m => m.Type == "agent"))?.Name
        ?? L.T("agents.agentFallback", "the agent");

    /// <summary>A new, empty conversation (the old one stays with the agent).</summary>
    public async Task NewChatAsync()
    {
        StopTurn();
        Transcript = null;
        TranscriptReplaced?.Invoke();
        State = ChatState.NeedsSetup;
        await RefreshAsync();
    }

    /// <summary>
    /// Trust changed: in a folder no longer trusted the agent stops at once (a running turn too); a folder
    /// trusted now gets its chat.
    /// </summary>
    public async Task TrustChangedAsync()
    {
        if (_host.RootFolder is { } folder && !_host.IsTrusted(folder))
        {
            StopTurn();
            _connection.Stop();
            Transcript = null;
            TranscriptReplaced?.Invoke();
            Set(ChatState.Untrusted, null);
            return;
        }

        if (State == ChatState.Untrusted)
        {
            State = ChatState.NeedsSetup;
            await RefreshAsync();
        }
    }

    /// <summary>The user pressed "Доверять папке" in the chat.</summary>
    public void TrustFolder() => _host.TrustRootFolder();

    /// <summary>The open folder changed: the conversation belongs to the old one.</summary>
    public Task FolderChangedAsync() => _sessionFolder == _host.RootFolder ? Task.CompletedTask : NewChatAsync();

    /// <summary>
    /// Sends a prompt. With <paramref name="attachFile"/> the active file goes along (its text, unsaved edits
    /// included, when the agent takes embedded files), with <paramref name="attachSelection"/> the selected text,
    /// and the <paramref name="files"/> the user added (pictures as images when the agent takes them).
    /// </summary>
    public async Task SendAsync(string text, bool attachFile, bool attachSelection, IReadOnlyList<string>? files = null)
    {
        if (string.IsNullOrWhiteSpace(text) || IsTurnRunning)
        {
            return;
        }

        if (_statusTask is { IsCompleted: false } reading)
        {
            await reading; // the session takes one prompt at a time
        }

        if (State != ChatState.Ready || Transcript is null)
        {
            await RefreshAsync();
            if (State != ChatState.Ready || Transcript is null)
            {
                return;
            }
        }

        var transcript = Transcript;
        files ??= [];
        var prompt = BuildPrompt(text.Trim(), attachFile, attachSelection);
        prompt.AddRange(FileBlocks(files));
        var attachments = Attachments(attachFile, attachSelection);
        attachments.AddRange(files.Select(Path.GetFileName).OfType<string>());
        transcript.AddUserMessage(text.Trim(), attachments);
        if (_connection.Info?.CanListSessions != true && _sessionFolder is { } historyFolder)
        {
            _history?.Touch(transcript.SessionId, historyFolder, text, DateTimeOffset.Now); // the agent keeps no list itself
        }
        using var turn = _connection.BeginTurn();
        _turn = new CancellationTokenSource();
        Message = null;
        Changed?.Invoke();
        FolderSnapshot? before = null;
        try
        {
            if (_review is not null && _sessionFolder is { } root)
            {
                before = await _review.BeginAsync(root); // the folder as it was, to show and undo what the turn changes
            }

            var client = await EnsureSessionAliveAsync();
            var stop = await client.PromptAsync(transcript.SessionId, prompt, _turn.Token);
            Message = stop switch
            {
                StopReason.Refusal => L.T("agents.stop.refusal", "The agent refused to answer this request."),
                StopReason.MaxTokens => L.T("agents.stop.maxTokens", "The answer was cut off: the agent hit the length limit."),
                StopReason.MaxTurnRequests => L.T("agents.stop.maxTurns", "The agent stopped: too many steps in one turn."),
                StopReason.Cancelled => L.T("agents.stop.cancelled", "Stopped."),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or IOException)
        {
            if (AgentConnection.IsAuthRequired(ex))
            {
                SignInNeeded();
            }
            else
            {
                Message = L.T("agents.errorPrefix", "Error:") + ex.Message;
            }
        }
        finally
        {
            if (before is not null && await _review!.EndAsync(before) is { } changes)
            {
                transcript.AddItem(changes);
            }

            if (_review?.Problem is { } problem)
            {
                Message ??= problem;
            }

            _turn.Dispose();
            _turn = null;
            Changed?.Invoke();
        }

        _ = RefreshLimitsAsync(force: true); // a turn spends the plan
    }

    /// <summary>
    /// The agent asked to sign in: its own sign-in for Codex; for Claude it means the key was refused (an API
    /// key is the only way a third-party product may use Claude).
    /// </summary>
    private void SignInNeeded()
    {
        if (_setup.SignsInWithAgent)
        {
            Set(ChatState.NeedsSignIn, null);
            return;
        }

        _connection.Stop();
        Set(ChatState.NeedsApiKey, L.T("agents.apiKey.rejected", "The key did not work: Anthropic did not accept it. Check the key in Claude Console and enter it again."));
    }

    /// <summary>Saves the user's API key (OS credential store) and starts the agent with it.</summary>
    public async Task SaveApiKeyAsync(string key)
    {
        if (_setup is not IApiKeyAgent agent || string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        agent.SetApiKey(key);
        _connection.Stop(); // a running adapter has the old key
        Transcript = null;
        TranscriptReplaced?.Invoke();
        State = ChatState.NeedsSetup;
        Message = null;
        await RefreshAsync();
    }

    /// <summary>Forgets the API key: the agent stops, the chat asks for a key again.</summary>
    public void ForgetApiKey()
    {
        if (_setup is not IApiKeyAgent agent)
        {
            return;
        }

        StopTurn();
        _connection.Stop();
        agent.DeleteApiKey();
        Transcript = null;
        TranscriptReplaced?.Invoke();
        Set(ChatState.NeedsApiKey, null);
    }

    // ---------- the review of a turn's changes ----------

    /// <summary>Shows what the turn did to one file in a diff tab.</summary>
    public async Task OpenDiffAsync(TurnChanges changes, FileChange file)
    {
        if (_review is null)
        {
            return;
        }

        var text = await _review.DiffAsync(changes, file);
        var full = Path.Combine(changes.Root, file.Path);
        _host.OpenDiff("agents-diff:" + full, Path.GetFileName(file.Path) + L.T("agents.diff.suffix", " · the agent's edit"), full, text);
    }

    /// <summary>Opens the changed file itself, at the first line the turn changed.</summary>
    public async Task OpenChangedFileAsync(TurnChanges changes, FileChange file)
    {
        var full = Path.Combine(changes.Root, file.Path);
        if (!File.Exists(full))
        {
            _host.SetStatus(L.T("agents.fileGone", "The file is gone:") + file.Path);
            return;
        }

        var line = _review is null || file.State == ChangeState.Reverted ? 0 : await _review.FirstChangedLineAsync(changes, file);
        await _host.OpenFileAtAsync(full, line, 0);
    }

    /// <summary>Undoes changes of a turn; returns the ones that changed again after it (left as they are unless <paramref name="force"/>d).</summary>
    public async Task<IReadOnlyList<FileChange>> RevertAsync(TurnChanges changes, IReadOnlyList<FileChange> files, bool force)
    {
        var changedSince = new List<FileChange>();
        if (_review is null)
        {
            return changedSince;
        }

        var failed = 0;
        var reverted = 0;
        foreach (var file in files.Where(f => f.State != ChangeState.Reverted))
        {
            switch (await _review.RevertAsync(changes, file, force))
            {
                case RevertResult.Done:
                    reverted++;
                    break;
                case RevertResult.ChangedSince:
                    changedSince.Add(file);
                    break;
                case RevertResult.NotKept or RevertResult.Failed:
                    failed++;
                    break;
            }
        }

        Transcript?.NotifyChanged(changes);
        if (reverted > 0)
        {
            await _host.ReloadOpenFilesFromDiskAsync();
        }

        if (failed > 0)
        {
            _host.SetStatus(L.Plural("agents.revertFailed", failed, "Agents: could not revert {0} file", "Agents: could not revert {0} files"));
        }
        else if (reverted > 0)
        {
            _host.SetStatus(L.Plural("agents.revertedFiles", reverted, "Agents: reverted {0} file", "Agents: reverted {0} files"));
        }

        return changedSince;
    }

    /// <summary>The user keeps what is left of the turn's changes.</summary>
    public void Keep(TurnChanges changes)
    {
        foreach (var file in changes.Files.Where(f => f.State == ChangeState.Open))
        {
            file.State = ChangeState.Kept;
        }

        Transcript?.NotifyChanged(changes);
    }

    /// <summary>
    /// Reads what is left of the plan: Codex's adapter answers "/status" itself (the model is not asked, the
    /// conversation does not change); its text is read into <see cref="Limits"/> instead of the chat. At most
    /// every 20 seconds unless <paramref name="force"/>d, never during a turn.
    /// </summary>
    public Task RefreshLimitsAsync(bool force = false)
    {
        if (!_setup.HasPlanLimits || Transcript is null || State != ChatState.Ready || IsTurnRunning || _statusTask is { IsCompleted: false }
            || (!force && DateTime.UtcNow - _limitsAt < TimeSpan.FromSeconds(20)))
        {
            return Task.CompletedTask;
        }

        _statusTask = ReadLimitsAsync(Transcript);
        return _statusTask;
    }

    private async Task ReadLimitsAsync(Transcript transcript)
    {
        using var turn = _connection.BeginTurn();
        _status = new System.Text.StringBuilder();
        try
        {
            var client = await EnsureSessionAliveAsync();
            await client.PromptAsync(transcript.SessionId, [new PromptText("/status")]);
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or IOException)
        {
            _status = null;
            return;
        }

        // The answer's chunks were posted before the prompt returned: read them once they are applied.
        var done = new TaskCompletionSource();
        Dispatcher.UIThread.Post(() =>
        {
            if (_status is { } text && AgentLimits.ParseStatus(text.ToString()) is { } limits)
            {
                Limits = limits;
                _limitsAt = DateTime.UtcNow;
            }

            _status = null;
            Changed?.Invoke();
            done.SetResult();
        }, DispatcherPriority.Background);
        await done.Task;
    }

    /// <summary>Stops the running turn (the agent finishes it as "cancelled").</summary>
    public void StopTurn()
    {
        try
        {
            _turn?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Changes a session setting (model, reasoning effort, mode).</summary>
    public async Task SetOptionAsync(string configId, string value)
    {
        if (Transcript is not { } transcript)
        {
            return;
        }

        try
        {
            var client = await EnsureSessionAliveAsync();
            transcript.SetConfigOptions(await client.SetConfigOptionAsync(transcript.SessionId, configId, value));
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or IOException)
        {
            Message = L.T("agents.optionFailed", "Could not change the setting:") + ex.Message;
            Changed?.Invoke();
        }
    }

    /// <summary>Stops the agent process (it starts again on the next prompt).</summary>
    public void StopAgent() => _connection.Stop();

    public void Dispose()
    {
        StopTurn();
        _connection.Dispose();
    }

    /// <summary>The IDE's proxy changed: the agent starts again with it at the next prompt; the conversation goes on.</summary>
    public void ProxyChanged() => _connection.RenewWhenFree();

    /// <summary>A new agent process in the open folder (the user profile without one), answering to this chat.</summary>
    private AcpClient StartAgent()
    {
        var (launch, problem) = _setup.Launch();
        if (launch is null)
        {
            throw new InvalidOperationException(problem);
        }

        var folder = _host.RootFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return AcpClient.Start(launch.FileName, launch.Arguments, folder, launch.Environment, this);
    }

    // ---------- the conversation ----------

    private async Task OpenSessionAsync()
    {
        if (_host.RootFolder is not { } folder)
        {
            Set(ChatState.NoFolder, null);
            return;
        }

        Set(ChatState.Starting, L.T("agents.starting", "Starting {0}…", _setup.Name));
        using var busy = _connection.BeginTurn(); // not stopped in the middle, for idleness or a new proxy
        try
        {
            var client = await _connection.GetAsync();
            var session = await client.NewSessionAsync(folder, McpServersFor(folder));
            _sessionFolder = folder;
            Transcript = new Transcript(session);
            TranscriptReplaced?.Invoke();
            Set(ChatState.Ready, null);
            _ = RefreshLimitsAsync();
            _ = _review?.WarmAsync(folder);
        }
        catch (Exception ex) when (AgentConnection.IsAuthRequired(ex))
        {
            SignInNeeded();
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Set(ChatState.Error, L.T("agents.startFailed", "{0} did not start:", _setup.Name) + ex.Message);
        }
    }

    /// <summary>
    /// The agent for the current conversation. After it was stopped for idleness, a new process takes the
    /// conversation back (session/load); what it replays is already on screen, so it is not applied again.
    /// </summary>
    private async Task<AcpClient> EnsureSessionAliveAsync()
    {
        var wasRunning = _connection.IsRunning;
        var client = await _connection.GetAsync();
        if (!wasRunning && Transcript is { } transcript && _sessionFolder is { } folder)
        {
            if (_connection.Info?.CanLoadSession != true)
            {
                throw new InvalidOperationException(L.T("agents.cannotContinue", "the agent restarted and cannot continue the conversation — start a new chat"));
            }

            _loading = true;
            try
            {
                await client.LoadSessionAsync(transcript.SessionId, folder, McpServersFor(folder));
            }
            finally
            {
                // Replayed updates posted before the answer are still in the queue: skip them too.
                Dispatcher.UIThread.Post(() => _loading = false, DispatcherPriority.Background);
            }
        }

        return client;
    }

    private void OnUpdate(string sessionId, SessionUpdate update)
    {
        if (_status is { } status && update is MessageChunk { Role: MessageRole.Agent } chunk)
        {
            status.Append(chunk.Text);
            return;
        }

        if (!_loading && Transcript is { } transcript && transcript.SessionId == sessionId)
        {
            transcript.Apply(update);
        }
    }

    private void OnStopped(string? reason)
    {
        if (reason is not null)
        {
            Message = L.T("agents.stopped", "{0} stopped:", _setup.Name) + reason.Split('\n').LastOrDefault();
            Changed?.Invoke();
        }
    }

    private List<PromptBlock> BuildPrompt(string text, bool attachFile, bool attachSelection)
    {
        var blocks = new List<PromptBlock> { new PromptText(text) };
        if (_host.Editor.Active is not { } document)
        {
            return blocks;
        }

        if (attachSelection && document.Selection is { Length: > 0 } selection)
        {
            var (startLine, _) = document.GetPosition(selection.Start);
            var (endLine, _) = document.GetPosition(selection.Start + selection.Length);
            blocks.Add(new PromptText(
                L.T("agents.selectionText", "Selection in {0}, lines {1}–{2}:\n```\n{3}\n```", document.FilePath, startLine + 1, endLine + 1, document.GetText(selection.Start, selection.Length))));
        }

        if (attachFile)
        {
            var embedded = AgentInfo?.AcceptsEmbeddedContext == true;
            blocks.Add(new PromptFile(document.FilePath, embedded ? document.GetText() : null));
        }

        return blocks;
    }

    /// <summary>The biggest file that goes along as text; bigger ones go as a link the agent can open.</summary>
    private const long MaxEmbeddedText = 512 * 1024;

    /// <summary>The biggest picture sent as an image.</summary>
    private const long MaxImage = 8 * 1024 * 1024;

    /// <summary>
    /// The user's added files: pictures as images (when the agent takes them), text files with their text
    /// (when it takes embedded files and they are small), anything else as a link to the file.
    /// </summary>
    private List<PromptBlock> FileBlocks(IReadOnlyList<string> files)
    {
        var blocks = new List<PromptBlock>();
        foreach (var path in files)
        {
            try
            {
                var info = new FileInfo(path);
                if (ImageType(path) is { } mime && AgentInfo?.AcceptsImages == true && info.Length <= MaxImage)
                {
                    blocks.Add(new PromptImage(mime, File.ReadAllBytes(path)));
                    continue;
                }

                string? text = null;
                if (AgentInfo?.AcceptsEmbeddedContext == true && info.Length <= MaxEmbeddedText)
                {
                    var open = OpenDocument(path)?.GetText();
                    text = open ?? (LooksLikeText(path) ? File.ReadAllText(path) : null);
                }

                blocks.Add(new PromptFile(path, text));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                blocks.Add(new PromptFile(path, null));
            }
        }

        return blocks;
    }

    internal static string? ImageType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => null,
    };

    /// <summary>No zero bytes in the first 8 KB: text, not a binary file.</summary>
    private static bool LooksLikeText(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[8192];
        var read = stream.Read(buffer, 0, buffer.Length);
        return Array.IndexOf(buffer, (byte)0, 0, read) < 0;
    }

    private List<string> Attachments(bool attachFile, bool attachSelection)
    {
        if (_host.Editor.Active is not { } document)
        {
            return [];
        }

        var notes = new List<string>();
        if (attachFile)
        {
            notes.Add(Path.GetFileName(document.FilePath));
        }

        if (attachSelection && document.Selection.Length > 0)
        {
            notes.Add(L.T("agents.selection", "selection"));
        }

        return notes;
    }

    private void Set(ChatState state, string? message)
    {
        State = state;
        Message = message;
        Changed?.Invoke();
    }

    // ---------- what the agent asks of the IDE (background thread) ----------

    Task<string?> IAcpClientHost.RequestPermissionAsync(PermissionRequest request, CancellationToken cancellationToken)
    {
        var pending = new PendingPermission(request);
        cancellationToken.Register(() => pending.Choose(null));
        Dispatcher.UIThread.Post(() => PermissionAsked?.Invoke(pending));
        return pending.Answer;
    }

    /// <summary>
    /// The text the user sees: the open tab's (unsaved edits included), else the file on disk. Only inside
    /// the project folder: an agent misled by a file's text must not read ~/.ssh through the IDE (docs/SECURITY.md, S5).
    /// </summary>
    Task<string> IAcpClientHost.ReadTextFileAsync(string path, int? line, int? limit, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            CheckInsideProject(path, write: false);
            var text = OpenDocument(path)?.GetText() ?? File.ReadAllText(path);
            return Lines(text, line, limit);
        }).GetTask();

    /// <summary>
    /// The new text goes into the file's tab as an unsaved edit (one undo step): nothing reaches the disk
    /// until the user saves. A file that does not exist yet is created empty first. Only inside the project
    /// folder and never in its .git (hooks there run programs).
    /// </summary>
    Task IAcpClientHost.WriteTextFileAsync(string path, string content, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            CheckInsideProject(path, write: true);
            if (!File.Exists(path) && OpenDocument(path) is null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, "", cancellationToken);
            }

            var current = OpenDocument(path)?.GetText() ?? await File.ReadAllTextAsync(path, cancellationToken);
            if (current == content)
            {
                return;
            }

            var (endLine, endCharacter) = EndOf(current);
            await _host.Editor.ApplyEditAsync(new WorkspaceEdit([new FileTextEdit(path, 0, 0, endLine, endCharacter, content)]));
        });

    private void CheckInsideProject(string path, bool write)
    {
        var root = _sessionFolder ?? _host.RootFolder;
        if (root is null || !IsInsideFolder(root, path, write))
        {
            throw new UnauthorizedAccessException(L.T("agents.projectOnly", "The IDE gives the agent only the files of the project folder: {0}", path));
        }
    }

    /// <summary>
    /// The path is in <paramref name="root"/> or below — also after following links: a symbolic link or a
    /// junction inside the project that points elsewhere does not count. With <paramref name="write"/>,
    /// the .git folder of the project is out too.
    /// </summary>
    internal static bool IsInsideFolder(string root, string path, bool write)
    {
        string full;
        string top;
        try
        {
            full = Path.GetFullPath(path);
            top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var relative = full[(top.Length + 1)..];
        var parts = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (write && parts.Length > 0 && string.Equals(parts[0], ".git", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Every existing step below the root that is a link must lead back inside.
        var current = top;
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (!info.Exists || !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            try
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                if (target is null || !IsInsideFolder(top, target, write: false) && !string.Equals(Path.TrimEndingDirectorySeparator(target), top, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch (IOException)
            {
                return false;
            }
        }

        return true;
    }

    private IEditorDocument? OpenDocument(string path) =>
        _host.Editor.OpenDocuments.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lines from <paramref name="line"/> (1-based), at most <paramref name="limit"/> of them.</summary>
    internal static string Lines(string text, int? line, int? limit)
    {
        if (line is null && limit is null)
        {
            return text;
        }

        var lines = text.Split('\n');
        var start = Math.Clamp((line ?? 1) - 1, 0, lines.Length);
        var count = Math.Clamp(limit ?? lines.Length, 0, lines.Length - start);
        return string.Join('\n', lines, start, count);
    }

    /// <summary>The zero-based line and character just after the end of a text.</summary>
    internal static (int Line, int Character) EndOf(string text)
    {
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return (line, text.Length - lineStart);
    }
}
