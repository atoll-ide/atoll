using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Editing;
using Atoll.Core.Localization;
using Atoll.Core.Settings;
using Atoll.Sdk;
using Atoll.Sdk.UI;
using WordPressPlugin.Core;
using WordPressPlugin.Views;

namespace WordPressPlugin;

/// <summary>
/// WordPress on top of the PHP plugin. In a WordPress folder (a site, its wp-content, a theme or a plugin):
/// Intelephense's WordPress stubs, the check against the WordPress Coding Standards on open and save, the fix
/// with phpcbf, WP-CLI commands and the Hooks tab. In any other folder it does nothing at all.
/// </summary>
public sealed class WordPressPluginEntry : IIdePlugin
{
    /// <summary>The source of the diagnostics in the Problems panel.</summary>
    private const string DiagnosticSource = "phpcs";

    /// <summary>Files longer than this are not sent to PHP_CodeSniffer (it takes seconds on them).</summary>
    private const int MaxCheckedLength = 1_000_000;

    /// <summary>A fish hook with its eye: the tab's icon.</summary>
    private const string HookIcon = "M 13.5 8 L 13.5 15.5 A 4.75 4.75 0 0 1 4 15.5 L 4 12.5 L 7 15 M 15.5 5.5 A 2 2 0 1 1 11.5 5.5 A 2 2 0 1 1 15.5 5.5";

    private readonly List<IDisposable> _registrations = new();
    private readonly Dictionary<IEditorDocument, CancellationTokenSource> _checks = new();
    private IIdeHost? _host;
    private WordPressProject? _project;
    private IDisposable? _stubs;
    private ISidePanel? _side;
    private HooksPanel? _panel;
    private bool _askedForPhpcs;
    private bool _checkOnSave = true;

    /// <summary>%APPDATA%\Atoll\extensions\wordpress: the plugin's own settings.</summary>
    internal static string DataFolder => Path.Combine(SettingsStore.Folder, "extensions", "wordpress");

    private static string SettingsFile => Path.Combine(DataFolder, "settings.json");

    public void Activate(IIdeHost host)
    {
        _host = host;
        _checkOnSave = LoadCheckOnSave();

        _registrations.Add(host.AddCommand("wordpress.phpcs.check", L.T("wordpress.command.check", "WordPress: Check the File Against the Coding Standards"), null,
            () => { if (host.Editor.Active is { } document) _ = CheckAsync(document, fromUser: true); }));
        _registrations.Add(host.AddCommand("wordpress.phpcs.fix", L.T("wordpress.command.fix", "WordPress: Fix the File by the Coding Standards (phpcbf)"), null,
            () => _ = FixActiveAsync()));
        _registrations.Add(host.AddCommand("wordpress.phpcs.toggle", L.T("wordpress.command.toggle", "WordPress: Check Against the Coding Standards on Open and Save — On/Off"), null,
            ToggleCheckOnSave));
        _registrations.Add(host.AddCommand("wordpress.hooks", L.T("wordpress.command.hooks", "WordPress: Show the Hooks"), null,
            () => { Detect(); _side?.Show(); }));
        foreach (var command in WpCli.Commands)
        {
            _registrations.Add(host.AddCommand("wordpress.wp." + command.Id, command.Title, null, () => _ = RunWpAsync(command.Arguments, command.Confirm)));
        }

        _registrations.Add(host.AddCommand("wordpress.wp.custom", L.T("wordpress.command.wpCustom", "WordPress: Run a WP-CLI Command…"), null,
            () => _ = RunCustomWpAsync()));

        host.RootFolderChanged += Detect;
        host.TrustChanged += OnTrustChanged;
        host.FileSaved += OnFileSaved;
        host.Editor.DocumentOpened += OnDocumentOpened;
        host.Editor.DocumentClosed += OnDocumentClosed;
        Detect();
    }

    public void Deactivate()
    {
        if (_host is { } host)
        {
            host.RootFolderChanged -= Detect;
            host.TrustChanged -= OnTrustChanged;
            host.FileSaved -= OnFileSaved;
            host.Editor.DocumentOpened -= OnDocumentOpened;
            host.Editor.DocumentClosed -= OnDocumentClosed;
            foreach (var document in host.Editor.OpenDocuments)
            {
                host.Editor.SetDiagnostics(document, DiagnosticSource, []);
            }
        }

        foreach (var check in _checks.Values)
        {
            check.Cancel();
        }

        _checks.Clear();
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        _stubs?.Dispose();
        _stubs = null;
        _side?.Dispose();
        _side = null;
        _panel = null;
        _project = null;
        _host = null;
    }

    /// <summary>The folder changed: WordPress or not, and what goes with it.</summary>
    private void Detect()
    {
        if (_host is not { } host)
        {
            return;
        }

        var project = WordPressProject.Detect(host.RootFolder);
        var was = _project;
        _project = project;
        if (project is null)
        {
            _stubs?.Dispose();
            _stubs = null;
            _side?.Dispose();
            _side = null;
            _panel = null;
            foreach (var document in host.Editor.OpenDocuments)
            {
                host.Editor.SetDiagnostics(document, DiagnosticSource, []);
            }

            return;
        }

        // Intelephense knows WordPress's functions, classes and hooks from its "wordpress" stubs.
        _stubs ??= host.AddLanguageServerSettings("php", new JsonObject { ["intelephense"] = new JsonObject { ["stubs"] = new JsonArray("wordpress") } });
        _side ??= host.AddSidePanel(new SidePanelOptions
        {
            Id = "wordpress.hooks", Title = L.T("wordpress.hooks.title", "Hooks"), ToolTip = L.T("wordpress.hooks.tip", "WordPress actions and filters of the folder"),
            Icon = HookIcon, CreateContent = () => _panel ??= new HooksPanel(host), Shown = () => _panel?.ShowFolder(_project?.Folder),
        });
        if (_panel is not null && _side.IsVisible)
        {
            _panel.ShowFolder(project.Folder);
        }

        if (was?.Folder != project.Folder)
        {
            host.SetStatus(project.Kind switch
            {
                WordPressKind.Theme => L.T("wordpress.found.theme", "WordPress theme “{0}”", project.Name),
                WordPressKind.Plugin => L.T("wordpress.found.plugin", "WordPress plugin “{0}”", project.Name),
                WordPressKind.Content => L.T("wordpress.found.content", "WordPress: wp-content of a site"),
                _ => L.T("wordpress.found.site", "WordPress site"),
            });
            foreach (var document in host.Editor.OpenDocuments)
            {
                OnDocumentOpened(document);
            }
        }
    }

    private void OnTrustChanged()
    {
        if (_host is { } host)
        {
            foreach (var document in host.Editor.OpenDocuments)
            {
                OnDocumentOpened(document);
            }
        }
    }

    private void OnDocumentOpened(IEditorDocument document)
    {
        if (_checkOnSave && ShouldCheck(document.FilePath))
        {
            _ = CheckAsync(document, fromUser: false);
        }
    }

    private void OnDocumentClosed(IEditorDocument document)
    {
        if (_checks.Remove(document, out var check))
        {
            check.Cancel();
        }
    }

    private void OnFileSaved(string path)
    {
        _panel?.FileSaved(path);
        if (_checkOnSave && ShouldCheck(path) && _host?.Editor.OpenDocuments.FirstOrDefault(d => d.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } document)
        {
            _ = CheckAsync(document, fromUser: false);
        }
    }

    /// <summary>A PHP file of the WordPress folder the user trusts: PHP_CodeSniffer runs the project's ruleset, which may load PHP code of the folder.</summary>
    private bool ShouldCheck(string path) =>
        _host is { } host && _project is { } project && path.EndsWith(".php", StringComparison.OrdinalIgnoreCase)
        && path.StartsWith(project.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        && host.IsTrusted(path);

    /// <summary>Checks the document's current text and shows the findings in the editor and the Problems panel.</summary>
    private async Task CheckAsync(IEditorDocument document, bool fromUser)
    {
        if (_host is not { } host)
        {
            return;
        }

        if (fromUser && !CanRunHere(document.FilePath))
        {
            return;
        }

        if (!fromUser && !ShouldCheck(document.FilePath))
        {
            return;
        }

        if (document.Length > MaxCheckedLength)
        {
            if (fromUser)
            {
                host.SetStatus(L.T("wordpress.phpcs.tooLong", "The file is too long for a check of the coding standards"));
            }

            return;
        }

        var setup = await SetupForAsync(document.FilePath, fromUser);
        if (setup is null || _host is null)
        {
            return;
        }

        if (_checks.Remove(document, out var previous))
        {
            previous.Cancel();
        }

        var cts = new CancellationTokenSource();
        _checks[document] = cts;
        var version = document.Version;
        var text = document.GetText();
        if (fromUser)
        {
            host.SetStatus(L.T("wordpress.phpcs.checking", "Checking against the coding standards…"));
        }

        PhpProcess.Result? result;
        try
        {
            result = await PhpProcess.RunAsync(setup.CheckArguments(document.FilePath), text, Path.GetDirectoryName(document.FilePath)!, TimeSpan.FromSeconds(60), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (_checks.TryGetValue(document, out var current) && ReferenceEquals(current, cts))
            {
                _checks.Remove(document);
            }
        }

        if (_host is null || cts.IsCancellationRequested)
        {
            return;
        }

        if (result is null)
        {
            host.SetStatus(L.T("wordpress.phpcs.noPhp", "The coding standards check needs PHP: install it in Settings → Tools"));
            return;
        }

        if (PhpcsReport.Parse(result.Output) is not { } messages)
        {
            host.SetStatus(L.T("wordpress.phpcs.failed", "PHP_CodeSniffer did not check the file: {0}", FirstLine(result.Errors.Length > 0 ? result.Errors : result.Output)));
            return;
        }

        if (document.Version != version)
        {
            return; // changed meanwhile: the next save checks again
        }

        var lines = text.Split('\n');
        var diagnostics = messages.Select(m =>
        {
            var lineIndex = Math.Clamp(m.Line - 1, 0, lines.Length - 1);
            var line = lines[lineIndex].TrimEnd('\r');
            var character = PhpcsReport.CharacterOf(line, m.Column, setup.TabWidth);
            var start = document.GetOffset(lineIndex, character);
            var length = Math.Max(PhpcsReport.LengthAt(line, character), 0);
            return new EditorDiagnostic(start, start + length, m.IsError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                m.Message, m.Source);
        }).ToList();
        host.Editor.SetDiagnostics(document, DiagnosticSource, diagnostics);
        if (fromUser)
        {
            host.SetStatus(messages.Count == 0
                ? L.T("wordpress.phpcs.clean", "The file follows the coding standards")
                : L.Plural("wordpress.phpcs.found", messages.Count, "{0} finding of the coding standards · {1} can be fixed with “WordPress: Fix the File”",
                    "{0} findings of the coding standards · {1} can be fixed with “WordPress: Fix the File”", messages.Count(m => m.Fixable)));
        }
    }

    /// <summary>phpcbf on the active file's text; the result replaces the text as one undoable edit.</summary>
    private async Task FixActiveAsync()
    {
        if (_host is not { } host || host.Editor.Active is not { } document || !CanRunHere(document.FilePath))
        {
            return;
        }

        var setup = await SetupForAsync(document.FilePath, fromUser: true);
        if (setup is null || _host is null)
        {
            return;
        }

        var version = document.Version;
        var text = document.GetText();
        host.SetStatus(L.T("wordpress.phpcs.fixing", "Fixing by the coding standards…"));
        var result = await PhpProcess.RunAsync(setup.FixArguments(document.FilePath), text, Path.GetDirectoryName(document.FilePath)!, TimeSpan.FromSeconds(120), CancellationToken.None);
        if (result is null)
        {
            host.SetStatus(L.T("wordpress.phpcs.noPhp", "The coding standards check needs PHP: install it in Settings → Tools"));
            return;
        }

        // phpcbf prints the text even when nothing changed; exit code 3 is an error of its own.
        if (result.ExitCode is not (0 or 1 or 2) || result.Output.Length == 0 && text.Length > 0)
        {
            host.SetStatus(L.T("wordpress.phpcs.fixFailed", "phpcbf did not fix the file: {0}", FirstLine(result.Errors.Length > 0 ? result.Errors : result.Output)));
            return;
        }

        if (document.Version != version)
        {
            host.SetStatus(L.T("wordpress.phpcs.changed", "The file changed while phpcbf worked: run the fix again"));
            return;
        }

        if (result.Output == text)
        {
            host.SetStatus(L.T("wordpress.phpcs.nothingToFix", "phpcbf has nothing to fix in this file"));
            return;
        }

        var (endLine, endCharacter) = EndOf(text);
        await host.Editor.ApplyEditAsync(new WorkspaceEdit([new FileTextEdit(document.FilePath, 0, 0, endLine, endCharacter, result.Output)]));
        host.SetStatus(L.T("wordpress.phpcs.fixed", "Fixed by the coding standards · Ctrl+Z undoes it"));
        await CheckAsync(document, fromUser: false);
    }

    /// <summary>A file of a trusted WordPress folder, or the user is told why not.</summary>
    private bool CanRunHere(string path)
    {
        if (_host is not { } host)
        {
            return false;
        }

        if (_project is null || !path.EndsWith(".php", StringComparison.OrdinalIgnoreCase))
        {
            host.SetStatus(L.T("wordpress.notHere", "The coding standards are checked in PHP files of a WordPress folder"));
            return false;
        }

        if (!host.IsTrusted(path))
        {
            host.SetStatus(L.T("wordpress.untrusted", "The folder is not trusted: PHP_CodeSniffer and WP-CLI run code of the folder, trust it first"));
            return false;
        }

        return true;
    }

    /// <summary>
    /// The project's PHP_CodeSniffer, or the IDE's copy; when there is neither, the IDE's copy is offered once
    /// per session (always when the user asked for a check).
    /// </summary>
    private async Task<PhpcsSetup?> SetupForAsync(string file, bool fromUser)
    {
        if (_host is not { } host || _project is not { } project)
        {
            return null;
        }

        if (PhpcsSetup.Find(file, project.Folder, host.FindTool("phpcs-wordpress")) is { } found)
        {
            return found;
        }

        if (!fromUser && _askedForPhpcs)
        {
            return null;
        }

        _askedForPhpcs = true;
        var folder = await host.EnsureToolAsync("phpcs-wordpress",
            L.T("wordpress.phpcs.needs", "Checking WordPress code against the WordPress Coding Standards needs PHP_CodeSniffer with the standards"));
        return folder is null ? null : PhpcsSetup.Find(file, project.Folder, folder);
    }

    private void ToggleCheckOnSave()
    {
        _checkOnSave = !_checkOnSave;
        SaveCheckOnSave(_checkOnSave);
        if (_host is { } host)
        {
            host.SetStatus(_checkOnSave
                ? L.T("wordpress.toggle.on", "WordPress: files are checked against the coding standards on open and save")
                : L.T("wordpress.toggle.off", "WordPress: the coding standards are checked only by the command"));
            if (!_checkOnSave)
            {
                foreach (var document in host.Editor.OpenDocuments)
                {
                    host.Editor.SetDiagnostics(document, DiagnosticSource, []);
                }
            }
        }
    }

    /// <summary>A WP-CLI command in a terminal tab, on WordPress itself (--path), after a question when it changes the site.</summary>
    private async Task RunWpAsync(IReadOnlyList<string> arguments, bool confirm)
    {
        if (_host is not { } host)
        {
            return;
        }

        if (_project?.SiteRoot is not { } site)
        {
            host.SetStatus(L.T("wordpress.wp.noSite", "WP-CLI works on a whole site: open a folder with WordPress itself (wp-load.php, wp-includes)"));
            return;
        }

        if (!host.IsTrusted(site))
        {
            host.SetStatus(L.T("wordpress.wp.untrusted", "WP-CLI loads the site's code (wp-config.php, plugins, the theme): trust the folder first"));
            return;
        }

        var line = "wp " + string.Join(" ", arguments);
        if (confirm)
        {
            var answer = await new ConfirmDialog(L.T("wordpress.wp.confirmTitle", "WP-CLI"),
                    L.T("wordpress.wp.confirm", "Run “{0}” on the site in {1}? It changes the site (its files or database); a backup first is a good idea.", line, site),
                    L.T("wordpress.wp.run", "Run"), null)
                .ShowDialog<ConfirmResult>(host.Window);
            if (answer != ConfirmResult.Save || _host is null)
            {
                return;
            }
        }

        var folder = await host.EnsureToolAsync("wp-cli", L.T("wordpress.wp.needs", "WordPress commands need WP-CLI"));
        if (folder is null || _host is null)
        {
            return;
        }

        host.OpenTerminal(new TerminalRequest
        {
            Title = line,
            Program = "php",
            Arguments = [Path.Combine(folder, "wp-cli.phar"), .. arguments, "--path=" + site],
            WorkingDirectory = site,
        });
    }

    private async Task RunCustomWpAsync()
    {
        if (_host is not { } host)
        {
            return;
        }

        var text = await new InputDialog(L.T("wordpress.wp.customTitle", "WP-CLI Command"),
                L.T("wordpress.wp.customLabel", "A command after “wp”, e.g. “option get siteurl” or “user list”:"), "", L.T("wordpress.wp.run", "Run"))
            .ShowDialog<string?>(host.Window);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var arguments = WpCli.SplitArguments(text.Trim());
        if (arguments.Count > 0 && arguments[0] == "wp")
        {
            arguments.RemoveAt(0);
        }

        if (arguments.Count > 0)
        {
            await RunWpAsync(arguments, confirm: false);
        }
    }

    private static bool LoadCheckOnSave()
    {
        try
        {
            return !File.Exists(SettingsFile)
                   || JsonNode.Parse(File.ReadAllText(SettingsFile))?["checkOnSave"]?.GetValue<bool>() != false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return true;
        }
    }

    private static void SaveCheckOnSave(bool value)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(SettingsFile, new JsonObject { ["checkOnSave"] = value }.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not saved: the choice lasts until the IDE closes.
        }
    }

    private static (int Line, int Character) EndOf(string text)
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

    private static string FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? L.T("wordpress.noAnswer", "no answer");
}
