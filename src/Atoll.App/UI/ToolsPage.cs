using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Atoll.Core.Toolchain;
using Atoll.Core.Localization;
using Atoll.Sdk.UI;

namespace Atoll.App.UI;

/// <summary>The tools of the enabled plugins and the IDE's copies no enabled plugin declares any more.</summary>
public sealed record PluginToolsView(IReadOnlyList<ToolStatus> Declared, IReadOnlyList<InstalledTool> Orphans)
{
    /// <summary>The readable name of a declared tool ("php" → "PHP"), or the id.</summary>
    public string NameOf(string id) =>
        Declared.FirstOrDefault(s => string.Equals(s.Definition.Id, id, StringComparison.OrdinalIgnoreCase))?.Definition.Name ?? id;
}

/// <summary>What the tools page can do with the plugins' tools (the window does it).</summary>
public sealed record ToolActions(
    Func<Task<PluginToolsView>> Load,
    Func<ToolDefinition, Task> Install,
    Func<InstalledTool, Task> Remove,
    Func<ToolDefinition, bool> IsInstalling,
    Func<ToolDefinition, InstalledTool?> InstalledCopy,
    Func<string, string> PluginName,
    Func<long, string> Size);

/// <summary>The C++ part of the page: the default compiler and installing MSVC (the window does it).</summary>
public sealed record CppActions(
    Func<string?> GetChoice,
    Action<string?> SetChoice,
    Func<Task> InstallMsvc,
    Func<bool> IsMsvcInstalling);

/// <summary>The proxy of the settings (the window keeps and applies it).</summary>
public sealed record ProxyActions(Func<string?> Get, Action<string?> Set);

/// <summary>
/// "Инструменты" page: which compilers, SDKs and programs the IDE found for building and running
/// code, and what is missing. The search runs only when the page is opened or refreshed.
/// </summary>
public sealed class ToolsPage : UserControl
{
    private readonly Func<bool, Task<ToolchainReport>> _scan;
    private readonly ToolActions? _tools;
    private readonly CppActions? _cppActions;
    private readonly StackPanel _pluginTools = new() { Spacing = 8 };
    private readonly StackPanel _cpp = new() { Spacing = 8, Margin = new Thickness(0, 0, 0, 14) };
    private ToolchainReport? _lastReport;
    private PluginToolsView? _lastView;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly Button _refresh = new() { Content = L.T("toolsPage.refresh", "Refresh") };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private bool _scanning;

    /// <param name="scan">Returns the report; true forces a new search instead of the remembered one.</param>
    public ToolsPage(Func<bool, Task<ToolchainReport>> scan, ToolActions? tools = null, CppActions? cpp = null, ProxyActions? proxy = null)
    {
        _scan = scan;
        _tools = tools;
        _cppActions = cpp;
        _summary.Classes.Add("caption");

        var intro = new TextBlock
        {
            Text = L.T("toolsPage.intro.1", "Compilers, SDKs and programs the IDE uses to build and run code. ")
                   + L.T("toolsPage.intro.2", "Visual Studio is not needed: Build Tools for Visual Studio and the .NET SDK are enough."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        intro.Classes.Add("caption");

        _refresh.Click += (_, _) => _ = LoadAsync(force: true);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(_refresh);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_summary);

        var content = new StackPanel { MaxWidth = 720, Margin = new Thickness(28, 22, 28, 28) };
        content.Children.Add(new TextBlock
        {
            Text = L.T("toolsPage.title", "Tools"),
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        }.WithFontSize(UiFont.Title));
        content.Children.Add(intro);
        if (proxy is not null)
        {
            content.Children.Add(ProxySection(proxy));
        }

        content.Children.Add(header);
        content.Children.Add(_pluginTools);
        content.Children.Add(_cpp);
        content.Children.Add(_list);
        Content = new ScrollViewer { Content = content };
    }

    /// <summary>The http proxy: applied with Enter or on leaving the field, an address that is not one is said below it.</summary>
    private static Control ProxySection(ProxyActions proxy)
    {
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "caption" } };
        var input = new TextBox { Classes = { "sideInput" }, Text = proxy.Get(), PlaceholderText = "http://host:port" };
        void ShowHint(bool wrong)
        {
            hint.Classes.Set("caption", !wrong);
            hint.Text = wrong
                ? L.T("toolsPage.proxy.wrong", "Not an http proxy address: “http://host:port”, without a name and password. The previous one stays.")
                : L.T("toolsPage.proxy.hint", "For the IDE's downloads and what it starts from now on: terminals, git over https, npm, agents. Empty — as Windows is set up.");
        }

        void Accept()
        {
            var text = input.Text?.Trim() ?? "";
            Uri? address = null;
            var wrong = text.Length > 0 && !Atoll.Core.Network.IdeProxy.TryParse(text, out address);
            ShowHint(wrong);
            var value = address is null ? null : $"http://{address.Authority}";
            if (!wrong && value != proxy.Get())
            {
                proxy.Set(value);
            }
        }

        input.LostFocus += (_, _) => Accept();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                Accept();
            }
        };
        ShowHint(wrong: false);

        var section = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 18) };
        section.Children.Add(new TextBlock { Classes = { "header" }, Text = L.T("toolsPage.proxy", "PROXY SERVER") });
        section.Children.Add(input);
        section.Children.Add(hint);
        return section;
    }

    public async Task LoadAsync(bool force)
    {
        if (_scanning)
        {
            return;
        }

        _scanning = true;
        _refresh.IsEnabled = false;
        _summary.Text = L.T("toolsPage.searching", "Searching…");
        try
        {
            var report = _scan(force);
            var tools = _tools?.Load();
            Show(await report);
            if (tools is not null)
            {
                ShowPluginTools(await tools);
            }

            ShowCpp();
        }
        catch (Exception e)
        {
            _summary.Text = L.T("toolsPage.searchFailed", "The search failed:") + e.Message;
        }
        finally
        {
            _scanning = false;
            _refresh.IsEnabled = true;
        }
    }

    private void Show(ToolchainReport report)
    {
        _list.Children.Clear();
        _lastReport = report;
        _summary.Text = L.T("toolsPage.searchTime", "The search took {0:0} ms", report.Elapsed.TotalMilliseconds);

        AddHeading(".NET");
        AddCard(".NET SDK",
            report.Dotnet is { Versions.Count: > 0 } dotnet ? $"{string.Join(", ", dotnet.Versions)} · {dotnet.Dotnet}" : L.T("toolsPage.notFound", "Not found"),
            report.CanBuildDotnet ? null : L.T("toolsPage.dotnetNeeded", "Needed to build and run C#."),
            warn: !report.CanBuildDotnet);

        AddHeading(L.T("toolsPage.programs", "Programs"));
        foreach (var tool in report.Tools)
        {
            var (state, warn) = tool.Problem switch
            {
                ToolProblem.None => ($"{tool.Version} · {tool.Path}", false),
                ToolProblem.StoreAlias => (L.T("toolsPage.storeAlias", "Only the Microsoft Store stub — the program itself is not installed"), true),
                ToolProblem.DoesNotStart => (L.T("toolsPage.doesNotStart", "Does not start: {0}", tool.Path), true),
                _ => (L.T("toolsPage.notFoundIt", "Not found"), false),
            };
            AddCard($"{tool.Spec.Name}", state, L.T("toolsPage.purpose", "What for: {0}", tool.Spec.Purpose), warn);
        }
    }

    /// <summary>Only the plugins' part again (after an install or removal): no new toolchain search.</summary>
    public async Task RefreshPluginToolsAsync()
    {
        if (_tools is null || _scanning)
        {
            return;
        }

        try
        {
            ShowPluginTools(await _tools.Load());
            ShowCpp();
        }
        catch (Exception e)
        {
            _pluginTools.Children.Clear();
            _pluginTools.Children.Add(new TextBlock { Text = L.T("toolsPage.pluginToolsFailed", "Could not check the programs of plugins:") + e.Message, TextWrapping = TextWrapping.Wrap });
        }
    }

    /// <summary>
    /// C++: the default compiler (the free one or MSVC), MSVC itself — what Visual Studio / Build Tools
    /// installation was found, or the button that opens Microsoft's installer with its terms — and the Windows SDK.
    /// </summary>
    private void ShowCpp()
    {
        _cpp.Children.Clear();
        if (_lastReport is not { } report)
        {
            return;
        }

        _cpp.Children.Add(Heading("C++", first: _pluginTools.Children.Count == 0));
        var free = _lastView?.Declared.FirstOrDefault(s => s.Definition.Id == CppCompilers.Free);
        var hasFree = free is { IsUsable: true };
        var hasMsvc = report.CppInstance is not null;

        if (_cppActions is { } actions)
        {
            var choice = actions.GetChoice();
            var effective = CppCompilers.Effective(choice, hasFree, hasMsvc);
            var state = effective switch
            {
                CppCompilers.Free => L.T("toolsPage.cpp.free", "Free (LLVM/Clang + MinGW)") + (choice is null ? L.T("toolsPage.cpp.auto", " — chosen automatically") : ""),
                CppCompilers.Msvc => L.T("toolsPage.cpp.msvc", "Microsoft compiler (MSVC)") + (choice is null ? L.T("toolsPage.cpp.auto", " — chosen automatically") : ""),
                _ => free is null
                    ? L.T("toolsPage.cpp.none.plugin", "None. The free compiler comes with the C/C++ plugin (enable it on the Plugins page), the Microsoft compiler — below")
                    : L.T("toolsPage.cpp.none", "None — install the free compiler or the Microsoft compiler (below)"),
            };
            var card = AddCard(_cpp, L.T("toolsPage.cpp.default", "Default compiler"), state,
                L.T("toolsPage.cpp.default.text.1", "For your own projects. A project that requires a particular compiler (a Visual Studio solution, Unreal,") +
                L.T("toolsPage.cpp.default.text.2", "a compiler in CMakePresets.json) gets it regardless of this choice."), warn: effective is null);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var (id, label, available) in new[]
                     {
                         ((string?)null, L.T("toolsPage.cpp.automatic", "Automatic"), true),
                         (CppCompilers.Free, L.T("toolsPage.cpp.freeShort", "Free"), hasFree),
                         (CppCompilers.Msvc, "Microsoft (MSVC)", hasMsvc),
                     })
            {
                var button = new Button { Content = label, IsEnabled = available || choice == id };
                // The chosen one in the accent color; all of them the same compact size.
                button.Classes.Add("small");
                if (choice == id)
                {
                    button.Classes.Add("primary");
                }
                if (!available)
                {
                    ToolTip.SetTip(button, L.T("toolsPage.cpp.installFirst", "Install this compiler first"));
                }

                button.Click += (_, _) => actions.SetChoice(id);
                buttons.Children.Add(button);
            }

            card.Children.Add(buttons);
        }

        // The free compiler (a tool of the C/C++ plugin): install, remove, its terms.
        if (free is not null && _tools is { } toolActions && _lastView is { } view)
        {
            AddToolCard(_cpp, free, view, toolActions);
        }

        if (report.VisualStudio.Count == 0)
        {
            var installing = _cppActions?.IsMsvcInstalling() ?? false;
            var card = AddCard(_cpp, L.T("toolsPage.cpp.msvc", "Microsoft compiler (MSVC)"),
                report.HasVsWhere
                    ? L.T("toolsPage.msvc.installerOnly", "Not installed: the Visual Studio Installer is there, but neither Visual Studio nor Build Tools")
                    : L.T("toolsPage.msvc.notInstalled", "Not installed"),
                L.T("toolsPage.msvc.text.1", "Needed for Visual Studio projects (.sln, .vcxproj), Unreal and libraries built with MSVC. Installed with Microsoft's official") +
                L.T("toolsPage.msvc.text.2", "installer (Build Tools for Visual Studio 2026, the C++ workload); administrator rights are needed,") +
                L.T("toolsPage.msvc.text.3", "and several gigabytes of disk.\n") +
                L.T("toolsPage.msvc.text.4", "Microsoft's terms: Build Tools may be used with a valid Visual Studio license. Visual Studio Community") +
                L.T("toolsPage.msvc.text.5", "is free for individuals, open-source projects, education and organizations of up to 5 people, except large ones (more than 250") +
                L.T("toolsPage.msvc.text.6", "computers or 1 million dollars of revenue a year) — those need Professional or Enterprise."),
                warn: false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            if (_cppActions is { } msvcActions)
            {
                var install = new Button { Content = installing ? L.T("toolsPage.msvc.installing", "Installing…") : L.T("toolsPage.msvc.install", "Install with the Microsoft Installer…"), IsEnabled = !installing };
                install.Classes.Add("small");
                install.Click += (_, _) => _ = msvcActions.InstallMsvc();
                buttons.Children.Add(install);
            }

            buttons.Children.Add(LinkButton(L.T("toolsPage.msvc.termsBuildTools", "Build Tools Terms"), MsvcSetup.BuildToolsLicenseUrl));
            buttons.Children.Add(LinkButton(L.T("toolsPage.msvc.termsCommunity", "Community Terms"), MsvcSetup.CommunityLicenseUrl));
            card.Children.Add(buttons);
        }

        foreach (var vs in report.VisualStudio)
        {
            AddInstance(_cpp, vs, report);
        }

        if (report.VisualStudio.Count > 0 || report.WindowsSdk is not null)
        {
            AddCard(_cpp, "Windows SDK",
                report.WindowsSdk is { } sdk ? $"{string.Join(", ", sdk.Versions)} · {sdk.Root}" : L.T("toolsPage.notFound", "Not found"),
                report.WindowsSdk is null ? L.T("toolsPage.windowsSdk.needed", "Needed by the Microsoft compiler; installed together with the C++ workload of Build Tools.") : null,
                warn: report.WindowsSdk is null && hasMsvc);
        }
    }

    private static Button LinkButton(string text, string url)
    {
        var link = new Button { Content = text };
        link.Classes.Add("small");
        ToolTip.SetTip(link, url);
        link.Click += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return link;
    }

    private void ShowPluginTools(PluginToolsView view)
    {
        _lastView = view;
        _pluginTools.Children.Clear();
        _pluginTools.Margin = default;
        if (_tools is not { } actions || (view.Declared.All(s => s.Definition.Id == CppCompilers.Free) && view.Orphans.Count == 0))
        {
            return;
        }

        // The toolchain list below starts with its own heading; keep the same gap as between its sections.
        _pluginTools.Margin = new Thickness(0, 0, 0, 14);
        _pluginTools.Children.Add(Heading(L.T("toolsPage.forLanguagePlugins", "For Language Plugins"), first: true));
        // The free C++ compiler is shown in the C++ section, next to MSVC and the default choice.
        foreach (var status in view.Declared.Where(s => s.Definition.Id != CppCompilers.Free)
                     .OrderBy(s => s.Definition.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            AddToolCard(_pluginTools, status, view, actions);
        }

        foreach (var tool in view.Orphans)
        {
            var card = AddCard(_pluginTools, tool.Name, L.T("toolsPage.ideCopy", "{0} · IDE copy · {1}", tool.Version, tool.Executable),
                L.T("toolsPage.ideCopy.unused", "No enabled plugin asks for it; it stays on the PATH of the IDE's terminals until it is removed."), warn: false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            buttons.Children.Add(RemoveButton(tool, actions));
            card.Children.Add(buttons);
        }
    }

    /// <summary>A plugin tool: where it comes from, install / remove, its license.</summary>
    private static void AddToolCard(Panel target, ToolStatus status, PluginToolsView view, ToolActions actions)
    {
        var definition = status.Definition;
        var (state, warn) = status.Source switch
        {
            ToolSource.Ide => (L.T("toolsPage.ideCopy", "{0} · IDE copy · {1}", status.Version, status.Path), false),
            ToolSource.System => ($"{status.Version} · {status.Path}", false),
            _ when status.SystemTooOld => (L.T("toolsPage.tooOld", "The computer has {0}, {1} or newer is needed", status.SystemCopy!.Version, definition.MinVersion), true),
            _ when status.SystemCopy is { Problem: ToolProblem.StoreAlias } => (L.T("toolsPage.storeAlias", "Only the Microsoft Store stub — the program itself is not installed"), true),
            _ => (L.T("toolsPage.notFoundIt", "Not found"), true),
        };

        var hint = L.T("toolsPage.neededBy", "Needed by the plugin “{0}”", actions.PluginName(definition.PluginId))
                   + (definition.Requires.Count > 0 ? L.T("toolsPage.worksThrough", " · works through {0}", string.Join(", ", definition.Requires.Select(r => view.NameOf(r)))) : "")
                   + (status.Source == ToolSource.Ide && status.SystemCopy is { IsUsable: true } system ? L.T("toolsPage.systemHasNewer", " · the computer has {0}; the IDE uses its own copy", system.Version) : "")
                   + (definition.Notice is { Length: > 0 } notice && status.Source != ToolSource.Ide ? "\n" + notice : "");
        var card = AddCard(target, definition.Name, state, hint, warn);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        if (status.Source != ToolSource.Ide)
        {
            if (status.CanInstall)
            {
                var size = definition.ApproxSize;
                var installing = actions.IsInstalling(definition);
                var install = new Button
                {
                    Content = installing ? L.T("toolsPage.installingShort", "Installing…") : L.T("toolsPage.installVersion", "Install {0}", definition.Version) + (size > 0 ? $" (≈ {actions.Size(size)})" : ""),
                    IsEnabled = !installing,
                };
                // One look for every "Install": a missing program is marked by the card's accent stripe, not the button.
                install.Classes.Add("small");
                ToolTip.SetTip(install, status.IsUsable
                    ? L.T("toolsPage.install.separate", "Put a separate copy into the IDE's folder: only the IDE's processes see it; the program on the computer does not change.")
                    : L.T("toolsPage.install.portable", "Download a portable archive into the IDE's folder (verified with SHA-256). No administrator rights needed; the system PATH is not changed."));
                install.Click += (_, _) =>
                {
                    install.IsEnabled = false;
                    install.Content = L.T("toolsPage.installingShort", "Installing…");
                    _ = actions.Install(definition);
                };
                buttons.Children.Add(install);
            }
            else
            {
                var none = new TextBlock { Text = L.T("toolsPage.noDownload", "The IDE does not download this program for this system."), TextWrapping = TextWrapping.Wrap };
                none.Classes.Add("caption");
                card.Children.Add(none);
            }
        }
        else if (actions.InstalledCopy(definition) is { } own)
        {
            buttons.Children.Add(RemoveButton(own, actions));
        }

        if (definition.License is { Length: > 0 } license && Uri.TryCreate(license, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            var link = new Button { Content = L.T("toolsPage.license", "License") };
            link.Classes.Add("small");
            ToolTip.SetTip(link, license);
            link.Click += (_, _) => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            buttons.Children.Add(link);
        }

        if (buttons.Children.Count > 0)
        {
            card.Children.Add(buttons);
        }
    }

    private static Button RemoveButton(InstalledTool tool, ToolActions actions)
    {
        var remove = new Button { Content = L.T("toolsPage.remove", "Remove") };
        remove.Classes.Add("small");
        ToolTip.SetTip(remove, L.T("toolsPage.remove.tip", "Remove the IDE copy: {0}", tool.Folder));
        remove.Click += (_, _) => _ = actions.Remove(tool);
        return remove;
    }

    private static void AddInstance(Panel target, VsInstance vs, ToolchainReport report)
    {
        var lines = new List<string> { $"{vs.Version} · {vs.Path}" };
        lines.Add(vs.Msvc is { } msvc ? $"MSVC {msvc.Version}: {msvc.Compiler}" : L.T("toolsPage.msvc.noCompiler", "The C++ compiler (MSVC) is not installed"));
        lines.Add(vs.MsBuild is { } msbuild ? $"MSBuild: {msbuild}" : L.T("toolsPage.msbuild.notFound", "MSBuild not found"));
        string? hint = !vs.IsComplete
            ? L.T("toolsPage.vs.broken", "The installation is incomplete or damaged: open the Visual Studio Installer and choose “Repair”.")
            : vs.Msvc is null ? L.T("toolsPage.vs.addWorkload", "Add the “Desktop development with C++” workload in the Visual Studio Installer.") : null;

        var card = AddCard(target, vs.Name + (vs.IsPrerelease ? L.T("toolsPage.vs.preview", " (preview)") : ""), string.Join("\n", lines), hint, warn: hint is not null);
        if (vs == report.CppInstance && vs.VcVarsAll is { } vcvars)
        {
            var result = new TextBlock { TextWrapping = TextWrapping.Wrap };
            result.Classes.Add("caption");
            var check = new Button { Content = L.T("toolsPage.vs.checkEnv", "Check the Compiler Environment"), HorizontalAlignment = HorizontalAlignment.Left };
            check.Classes.Add("small");
            ToolTip.SetTip(check, L.T("toolsPage.vs.checkEnv.tip", "Runs vcvarsall.bat, like the Developer Command Prompt, and shows what it set up."));
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                result.Text = L.T("toolsPage.vs.checkEnv.running", "Running vcvarsall.bat…");
                var clock = Stopwatch.StartNew();
                var arch = VisualStudioLocator.VcVarsArchitecture(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
                var env = await Task.Run(() => DevEnvironment.CaptureAsync(ToolchainLookup.System, vcvars, arch));
                result.Text = env.Environment is { } e
                    ? L.T("toolsPage.vs.checkEnv.done", "Done in {0:0.0} s ({1}): variables changed — {2}", clock.Elapsed.TotalSeconds, arch, e.Changed.Count)
                      + (e.Changed.TryGetValue("VCToolsVersion", out var ver) ? $", VCToolsVersion {ver}" : "")
                      + (e.Changed.TryGetValue("WindowsSDKVersion", out var sdk) ? $", Windows SDK {sdk.TrimEnd('\\')}" : "")
                    : L.T("toolsPage.vs.checkEnv.error", "Error: {0}", env.Error);
                check.IsEnabled = true;
            };
            card.Children.Add(check);
            card.Children.Add(result);
        }
    }

    private void AddHeading(string title) => _list.Children.Add(Heading(title, first: _list.Children.Count == 0));

    private static TextBlock Heading(string title, bool first) => new TextBlock
    {
        Text = title,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, first ? 0 : 14, 0, 0),
    }.WithFontSize(UiFont.Large);

    private StackPanel AddCard(string title, string state, string? hint, bool warn) => AddCard(_list, title, state, hint, warn);

    private static StackPanel AddCard(Panel list, string title, string state, string? hint, bool warn)
    {
        var info = new StackPanel { Spacing = 4 };
        info.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Large));
        var stateText = new TextBlock { Text = state, TextWrapping = TextWrapping.Wrap };
        info.Children.Add(stateText);
        if (hint is not null)
        {
            var hintText = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap };
            hintText.Classes.Add("caption");
            info.Children.Add(hintText);
        }

        var card = new Border { Padding = new Thickness(14, 12), Child = info };
        card.Classes.Add("surface");
        if (warn)
        {
            card.BorderThickness = new Thickness(3, 0, 0, 0);
            card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Ide.Accent"));
        }

        list.Children.Add(card);
        return info;
    }
}
