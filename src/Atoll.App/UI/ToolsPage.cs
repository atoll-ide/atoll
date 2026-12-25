using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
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
    Func<string, string> PluginIcon,
    Func<string, string?> OfferedBy,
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
/// The Tools page: the compilers, SDKs and programs the IDE found for building and running code, and what is
/// missing — a list on the left, the chosen one on the right with its buttons. The search runs only when the page
/// is opened or refreshed.
/// </summary>
public sealed class ToolsPage : UserControl
{
    private const string DotnetTool = "dotnet";

    /// <summary>One thing of the page: its row and what is shown when it is chosen.</summary>
    private sealed record Item(ListRow Row, Func<IEnumerable<Control>> Details);

    private readonly Func<bool, Task<ToolchainReport>> _scan;
    private readonly ToolActions? _tools;
    private readonly CppActions? _cppActions;
    private readonly ListDetailsView _view;
    private readonly Control? _proxy;
    private readonly TextBox _proxyInput = new() { Classes = { "sideInput" }, PlaceholderText = "http://host:port", Tag = "proxy", MinWidth = 260 };
    private readonly Button _refresh = new() { Content = L.T("toolsPage.refresh", "Refresh"), Classes = { "small" } };
    private readonly TextBlock _summary = Details.Caption("");
    private Dictionary<string, Item> _items = new(StringComparer.Ordinal);
    private ToolchainReport? _report;
    private PluginToolsView? _plugins;
    private bool _scanning;
    private bool _rebuildLater;

    /// <param name="scan">Returns the report; true forces a new search instead of the remembered one.</param>
    public ToolsPage(Func<bool, Task<ToolchainReport>> scan, ToolActions? tools = null, CppActions? cpp = null, ProxyActions? proxy = null)
    {
        _scan = scan;
        _tools = tools;
        _cppActions = cpp;
        _proxy = proxy is null ? null : ProxySection(proxy);
        _view = new ListDetailsView(id => _items.TryGetValue(id, out var item) ? item.Details() : [],
            L.T("toolsPage.filter", "Find a tool"), L.T("toolsPage.back", "All Tools"));
        _view.SearchChanged += Rebuild;

        _refresh.Click += (_, _) => _ = LoadAsync(force: true);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        var side = new WrapPanel { ItemSpacing = 10, LineSpacing = 6 };
        side.Children.Add(_summary);
        side.Children.Add(_refresh);
        var title = new TextBlock { Text = L.T("toolsPage.title", "Tools"), FontWeight = FontWeight.SemiBold }.WithFontSize(UiFont.Title);
        _view.Header.Children.Add(new SideBySide(title, side, minMain: 120));
        _view.Header.Children.Add(Details.Caption(L.T("toolsPage.intro.1", "Compilers, SDKs and programs the IDE uses to build and run code. ")
                                                  + L.T("toolsPage.intro.2", "Visual Studio is not needed: Build Tools for Visual Studio and the .NET SDK are enough.")));
        Content = _view;
    }

    /// <summary>Puts the cursor into the search field (Ctrl+F).</summary>
    public void FocusSearch() => _view.FocusSearch();

    public async Task LoadAsync(bool force)
    {
        if (_scanning)
        {
            return;
        }

        _scanning = true;
        _refresh.IsEnabled = false;
        _summary.Text = L.T("toolsPage.searching", "Searching…");
        Rebuild();
        try
        {
            var report = _scan(force);
            var tools = _tools?.Load();
            _report = await report;
            if (tools is not null)
            {
                _plugins = await tools;
            }

            _summary.Text = L.T("toolsPage.searchTime", "The search took {0:0} ms", _report.Elapsed.TotalMilliseconds);
        }
        catch (Exception e)
        {
            _summary.Text = L.T("toolsPage.searchFailed", "The search failed: ") + e.Message;
        }
        finally
        {
            _scanning = false;
            _refresh.IsEnabled = true;
            Rebuild();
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
            _plugins = await _tools.Load();
        }
        catch (Exception e)
        {
            _summary.Text = L.T("toolsPage.pluginToolsFailed", "Could not check the programs of plugins: ") + e.Message;
        }

        Rebuild();
    }

    /// <summary>Makes the list from what was found.</summary>
    private void Rebuild()
    {
        if (_proxyInput.IsKeyboardFocusWithin)
        {
            _rebuildLater = true; // an address is being typed: taking the field away would accept half of it
            return;
        }

        _rebuildLater = false;
        var groups = new List<(string Id, string Title, List<Item> Items)>();
        if (_report is { } report)
        {
            groups.Add(("cpp", "C++", CppItems(report)));
            groups.Add(("dotnet", ".NET", DotnetItems(report)));
            groups.Add(("plugins", L.T("toolsPage.forPlugins", "For Plugins"), PluginItems()));
            groups.Add(("programs", L.T("toolsPage.otherPrograms", "Other Programs"), ProgramItems(report)));
        }

        if (_proxy is not null)
        {
            var row = new ListRow("proxy", Icons.Globe, L.T("toolsPage.proxy", "Proxy Server"),
                _proxyInput.Text is { Length: > 0 } address ? address : L.T("toolsPage.proxy.none", "As Windows is set up"));
            groups.Add(("network", L.T("toolsPage.network", "Network"),
                [new Item(row, () => [Details.Head(Icons.Globe, row.Name, row.Summary), _proxy])]));
        }

        _items = groups.SelectMany(g => g.Items).ToDictionary(i => i.Row.Id, StringComparer.Ordinal);
        var words = _view.SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = groups
            .Select(g => new ListRowGroup(g.Id, g.Title, g.Items.Select(i => i.Row)
                .Where(r => words.All(w => $"{r.Name} {r.Summary} {r.Id}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList()))
            .Where(g => g.Rows.Count > 0)
            .ToList();
        _view.Show(shown, L.T("toolsPage.nothingFound", "Nothing found"), _items.ContainsKey);
    }

    // ---------- C++ ----------

    /// <summary>
    /// The default compiler (the free one or MSVC), the free one, MSVC itself — what Visual Studio / Build Tools
    /// installation was found, or the button that opens Microsoft's installer with its terms — and the Windows SDK.
    /// </summary>
    private List<Item> CppItems(ToolchainReport report)
    {
        var items = new List<Item>();
        var free = _plugins?.Declared.FirstOrDefault(s => s.Definition.Id == CppCompilers.Free);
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
                _ => L.T("toolsPage.cpp.noneShort", "None"),
            };
            var row = new ListRow("cpp:default", "C++", L.T("toolsPage.cpp.default", "Default compiler"), state) { IsDimmed = effective is null };
            items.Add(new Item(row, () => DefaultCompiler(row, actions, choice, effective, free is null, hasFree, hasMsvc)));
        }

        if (free is not null)
        {
            items.Add(ToolItem(free));
        }

        if (report.VisualStudio.Count == 0)
        {
            var installing = _cppActions?.IsMsvcInstalling() ?? false;
            var row = new ListRow("cpp:msvc", "MS", L.T("toolsPage.cpp.msvc", "Microsoft compiler (MSVC)"), L.T("toolsPage.msvc.notInstalled", "Not installed"))
            {
                Notice = installing ? L.T("toolsPage.msvc.installing", "Installing…") : null,
                IsDimmed = !installing,
            };
            items.Add(new Item(row, () => MissingMsvc(row, report, installing)));
        }

        foreach (var vs in report.VisualStudio)
        {
            items.Add(InstanceItem(vs, report));
        }

        if (report.VisualStudio.Count > 0 || report.WindowsSdk is not null)
        {
            var sdk = report.WindowsSdk;
            var versions = sdk is null ? "" : string.Join(", ", sdk.Versions);
            var isProblem = sdk is null && hasMsvc; // the compiler is there, but nothing can be built without it
            var row = new ListRow("cpp:sdk", "SDK", "Windows SDK", sdk is null ? L.T("toolsPage.notFound", "Not found") : versions)
            {
                IsDimmed = sdk is null,
                Notice = isProblem ? L.T("toolsPage.notFound", "Not found") : null,
                IsError = isProblem,
            };
            items.Add(new Item(row, () => Simple(row,
                L.T("toolsPage.windowsSdk.needed", "Needed by the Microsoft compiler; installed together with the C++ workload of Build Tools."),
                (L.T("toolsPage.fact.path", "Where"), sdk?.Root ?? ""))));
        }

        return items;
    }

    private static IEnumerable<Control> DefaultCompiler(ListRow row, CppActions actions, string? choice, string? effective, bool noPlugin, bool hasFree, bool hasMsvc)
    {
        yield return Details.Head(row.Icon, row.Name, row.Summary);
        var buttons = Details.Buttons();
        foreach (var (id, label, available) in new[]
                 {
                     ((string?)null, L.T("toolsPage.cpp.automatic", "Automatic"), true),
                     (CppCompilers.Free, L.T("toolsPage.cpp.freeShort", "Free"), hasFree),
                     (CppCompilers.Msvc, "Microsoft (MSVC)", hasMsvc),
                 })
        {
            // The chosen one in the accent color; all of them the same compact size.
            var button = new Button { Content = label, IsEnabled = available || choice == id, Classes = { "small" }, Tag = "compiler:" + id };
            button.Classes.Set("primary", choice == id);
            if (!available)
            {
                ToolTip.SetTip(button, L.T("toolsPage.cpp.installFirst", "Install this compiler first"));
            }

            button.Click += (_, _) => actions.SetChoice(id);
            buttons.Children.Add(button);
        }

        yield return buttons;
        if (effective is null)
        {
            yield return Details.Text(noPlugin
                ? L.T("toolsPage.cpp.none.plugin", "None. The free compiler comes with the C/C++ plugin (enable it on the Plugins page), the Microsoft compiler is in this list")
                : L.T("toolsPage.cpp.none", "None: install the free compiler or the Microsoft compiler from this list"));
        }

        yield return Details.Text(L.T("toolsPage.cpp.default.text.1", "For your own projects. A project that requires a particular compiler (a Visual Studio solution, Unreal, ") +
                                  L.T("toolsPage.cpp.default.text.2", "a compiler in CMakePresets.json) gets it regardless of this choice."));
    }

    private IEnumerable<Control> MissingMsvc(ListRow row, ToolchainReport report, bool installing)
    {
        yield return Details.Head(row.Icon, row.Name, report.HasVsWhere
            ? L.T("toolsPage.msvc.installerOnly", "Not installed: the Visual Studio Installer is there, but neither Visual Studio nor Build Tools")
            : L.T("toolsPage.msvc.notInstalled", "Not installed"));
        var buttons = Details.Buttons();
        if (_cppActions is { } actions)
        {
            var install = new Button
            {
                Content = installing ? L.T("toolsPage.msvc.installing", "Installing…") : L.T("toolsPage.msvc.install", "Install with the Microsoft Installer…"),
                IsEnabled = !installing,
                Classes = { "small" },
                Tag = "install",
            };
            install.Click += (_, _) => _ = actions.InstallMsvc();
            buttons.Children.Add(install);
        }

        buttons.Children.Add(LinkButton(L.T("toolsPage.msvc.termsBuildTools", "Build Tools Terms"), MsvcSetup.BuildToolsLicenseUrl));
        buttons.Children.Add(LinkButton(L.T("toolsPage.msvc.termsCommunity", "Community Terms"), MsvcSetup.CommunityLicenseUrl));
        yield return buttons;
        yield return Details.Text(
            L.T("toolsPage.msvc.text.1", "Needed for Visual Studio projects (.sln, .vcxproj), Unreal and libraries built with MSVC. Installed with Microsoft's official ") +
            L.T("toolsPage.msvc.text.2", "installer (Build Tools for Visual Studio 2026, the C++ workload); administrator rights are needed, ") +
            L.T("toolsPage.msvc.text.3", "and several gigabytes of disk.\n") +
            L.T("toolsPage.msvc.text.4", "Microsoft's terms: Build Tools may be used with a valid Visual Studio license. Visual Studio Community ") +
            L.T("toolsPage.msvc.text.5", "is free for individuals, open-source projects, education and organizations of up to 5 people, except large ones (more than 250 ") +
            L.T("toolsPage.msvc.text.6", "computers or 1 million dollars of revenue a year) — those need Professional or Enterprise."));
    }

    private static Item InstanceItem(VsInstance vs, ToolchainReport report)
    {
        string? problem = !vs.IsComplete
            ? L.T("toolsPage.vs.broken", "The installation is incomplete or damaged: open the Visual Studio Installer and choose “Repair”.")
            : vs.Msvc is null ? L.T("toolsPage.vs.addWorkload", "Add the “Desktop development with C++” workload in the Visual Studio Installer.") : null;
        var row = new ListRow("vs:" + vs.Path, "VS", vs.Name + (vs.IsPrerelease ? L.T("toolsPage.vs.preview", " (preview)") : ""), $"{vs.Version}")
        {
            Notice = problem,
            IsError = !vs.IsComplete,
        };
        return new Item(row, () => Instance(row, vs, report, problem));
    }

    private static IEnumerable<Control> Instance(ListRow row, VsInstance vs, ToolchainReport report, string? problem)
    {
        yield return Details.Head(row.Icon, row.Name, row.Summary);
        if (problem is not null)
        {
            yield return Details.Text(problem);
        }

        yield return Details.Facts(
        [
            (L.T("toolsPage.fact.path", "Where"), vs.Path),
            ("MSVC", vs.Msvc is { } msvc ? $"{msvc.Version} · {msvc.Compiler}" : L.T("toolsPage.msvc.noCompiler", "The C++ compiler (MSVC) is not installed")),
            ("MSBuild", vs.MsBuild ?? L.T("toolsPage.msbuild.notFound", "MSBuild not found")),
        ]);
        if (vs != report.CppInstance || vs.VcVarsAll is not { } vcvars)
        {
            yield break;
        }

        var result = Details.Caption("");
        var check = new Button { Content = L.T("toolsPage.vs.checkEnv", "Check the Compiler Environment"), Classes = { "small" }, HorizontalAlignment = HorizontalAlignment.Left };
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
        yield return check;
        yield return result;
    }

    // ---------- .NET, programs of plugins, other programs ----------

    private List<Item> DotnetItems(ToolchainReport report)
    {
        var versions = report.Dotnet is { Versions.Count: > 0 } dotnet ? string.Join(", ", dotnet.Versions) : null;
        // The C# plugin can install the SDK: then one entry says both what is there and what can be installed.
        if (_plugins?.Declared.FirstOrDefault(s => s.Definition.Id == DotnetTool) is { } declared)
        {
            return [ToolItem(declared, versions)];
        }

        var row = new ListRow("dotnet", "NET", ".NET SDK", versions ?? L.T("toolsPage.notFound", "Not found")) { IsDimmed = versions is null };
        return
        [
            new Item(row, () => Simple(row, L.T("toolsPage.dotnetNeeded", "Needed to build and run C#."),
                (L.T("toolsPage.fact.path", "Where"), report.Dotnet?.Dotnet ?? ""))),
        ];
    }

    private List<Item> PluginItems()
    {
        if (_plugins is not { } view || _tools is not { } actions)
        {
            return [];
        }

        var items = view.Declared.Where(s => s.Definition.Id is not (CppCompilers.Free or DotnetTool))
            .OrderBy(s => s.Definition.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => ToolItem(s))
            .ToList();
        foreach (var tool in view.Orphans)
        {
            var row = new ListRow("orphan:" + tool.Folder, IconFor(tool.Id, null), tool.Name, L.T("toolsPage.row.ide", "{0} · IDE copy", tool.Version));
            items.Add(new Item(row, () =>
            [
                Details.Head(row.Icon, row.Name, row.Summary),
                Details.Buttons(RemoveButton(tool, actions)),
                Details.Text(L.T("toolsPage.ideCopy.unused", "No enabled plugin asks for it; it stays on the PATH of the IDE's terminals until it is removed.")),
                Details.Facts([(L.T("toolsPage.fact.path", "Where"), tool.Executable)]),
            ]));
        }

        return items;
    }

    /// <summary>Programs the IDE only uses when they are there; those a plugin asks for are in its group.</summary>
    private List<Item> ProgramItems(ToolchainReport report)
    {
        var declared = (_plugins?.Declared ?? []).Select(s => s.Definition.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return report.Tools.Where(t => !declared.Contains(t.Spec.Id)).Select(tool =>
        {
            var broken = tool.Problem == ToolProblem.DoesNotStart;
            var state = tool.Problem switch
            {
                ToolProblem.None => tool.Version ?? "",
                ToolProblem.StoreAlias => L.T("toolsPage.storeAlias", "Only the Microsoft Store stub — the program itself is not installed"),
                ToolProblem.DoesNotStart => L.T("toolsPage.doesNotStart", "Does not start: {0}", tool.Path),
                _ => L.T("toolsPage.notFoundIt", "Not found"),
            };
            var row = new ListRow("program:" + tool.Spec.Id, IconFor(tool.Spec.Id, null), tool.Spec.Name, state)
            {
                IsDimmed = !tool.IsUsable,
                Notice = broken ? state : null,
                IsError = broken,
            };
            return new Item(row, () => Simple(row, L.T("toolsPage.purpose", "What for: {0}", tool.Spec.Purpose),
                (L.T("toolsPage.fact.path", "Where"), broken ? "" : tool.Path ?? ""),
                (L.T("toolsPage.fact.offeredBy", "Can be installed by the plugin"), tool.IsUsable ? "" : _tools?.OfferedBy(tool.Spec.Id) ?? "")));
        }).ToList();
    }

    private static IEnumerable<Control> Simple(ListRow row, string text, params (string Name, string Value)[] facts)
    {
        yield return Details.Head(row.Icon, row.Name, row.Notice ?? row.Summary, row.IsError);
        yield return Details.Text(text);
        if (facts.Where(f => f.Value.Length > 0).ToList() is { Count: > 0 } known)
        {
            yield return Details.Facts(known);
        }
    }

    /// <summary>A program a plugin declares.</summary>
    /// <param name="allVersions">All installed versions, when there can be several (.NET SDK).</param>
    private Item ToolItem(ToolStatus status, string? allVersions = null)
    {
        var definition = status.Definition;
        var installing = _tools?.IsInstalling(definition) ?? false;
        var (state, isProblem) = status.Source switch
        {
            ToolSource.Ide => (L.T("toolsPage.row.ide", "{0} · IDE copy", status.Version), false),
            ToolSource.System => (L.T("toolsPage.row.system", "{0} · on the computer", status.Version), false),
            _ when status.SystemTooOld => (L.T("toolsPage.tooOld", "The computer has {0}, {1} or newer is needed", status.SystemCopy!.Version, definition.MinVersion), true),
            _ when status.SystemCopy is { Problem: ToolProblem.StoreAlias } => (L.T("toolsPage.storeAlias", "Only the Microsoft Store stub — the program itself is not installed"), true),
            _ => (L.T("toolsPage.notFoundIt", "Not found"), false),
        };
        var row = new ListRow("tool:" + definition.Id, IconFor(definition.Id, definition.PluginId), definition.Name, state)
        {
            IsDimmed = !status.IsUsable && !installing,
            Notice = installing ? L.T("toolsPage.installingShort", "Installing…") : isProblem ? state : null,
        };
        return new Item(row, () => Tool(row, status, state, allVersions));
    }

    private IEnumerable<Control> Tool(ListRow row, ToolStatus status, string state, string? allVersions)
    {
        var definition = status.Definition;
        yield return Details.Head(row.Icon, row.Name, state);
        if (_tools is not { } actions || _plugins is not { } view)
        {
            yield break;
        }

        var buttons = Details.Buttons();
        if (status.Source == ToolSource.Ide)
        {
            if (actions.InstalledCopy(definition) is { } own)
            {
                buttons.Children.Add(RemoveButton(own, actions));
            }
        }
        else if (status.CanInstall)
        {
            buttons.Children.Add(InstallButton(status, actions));
        }

        var license = definition.License ?? "";
        var hasLink = Uri.TryCreate(license, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        if (hasLink)
        {
            buttons.Children.Add(LinkButton(L.T("toolsPage.license", "License"), uri!.AbsoluteUri));
        }

        if (buttons.Children.Count > 0)
        {
            yield return buttons;
        }

        if (status.Source != ToolSource.Ide && !status.CanInstall)
        {
            yield return Details.Caption(L.T("toolsPage.noDownload", "The IDE does not download this program for this system."));
        }

        if (definition.Description is { Length: > 0 } description)
        {
            yield return Details.Text(description);
        }

        if (definition.Notice is { Length: > 0 } notice)
        {
            yield return Details.Text(notice);
        }

        var facts = new List<(string Name, string Value)>
        {
            (L.T("toolsPage.fact.plugin", "Needed by the plugin"), actions.PluginName(definition.PluginId)),
            (L.T("toolsPage.fact.through", "Works through"), string.Join(", ", definition.Requires.Select(r => view.NameOf(r)))),
            (L.T("toolsPage.fact.versions", "All versions"), allVersions ?? ""),
            (L.T("toolsPage.fact.path", "Where"), status.Path ?? ""),
            (L.T("toolsPage.fact.system", "Also on the computer"), status.Source == ToolSource.Ide && status.SystemCopy is { IsUsable: true } system
                ? L.T("toolsPage.systemHas", "{0}; the IDE uses its own copy", system.Version) : ""),
            (L.T("toolsPage.license", "License"), hasLink ? "" : license),
        };
        yield return Details.Facts(facts.Where(f => f.Value.Length > 0).ToList());
    }

    private static Button InstallButton(ToolStatus status, ToolActions actions)
    {
        var definition = status.Definition;
        var size = definition.ApproxSize;
        var installing = actions.IsInstalling(definition);
        var install = new Button
        {
            Content = installing ? L.T("toolsPage.installingShort", "Installing…") : L.T("toolsPage.installVersion", "Install {0}", definition.Version) + (size > 0 ? $" (≈ {actions.Size(size)})" : ""),
            IsEnabled = !installing,
            Classes = { "small" },
            Tag = "install",
        };
        install.Classes.Set("primary", !status.IsUsable);
        ToolTip.SetTip(install, status.IsUsable
            ? L.T("toolsPage.install.separate", "Put a separate copy into the IDE's folder: only the IDE's processes see it; the program on the computer does not change.")
            : L.T("toolsPage.install.portable", "Download a portable archive into the IDE's folder (verified with SHA-256). No administrator rights needed; the system PATH is not changed."));
        install.Click += (_, _) =>
        {
            install.IsEnabled = false;
            install.Content = L.T("toolsPage.installingShort", "Installing…");
            _ = actions.Install(definition);
        };
        return install;
    }

    private static Button RemoveButton(InstalledTool tool, ToolActions actions)
    {
        var remove = new Button { Content = L.T("toolsPage.remove", "Remove"), Classes = { "small" }, Tag = "remove" };
        ToolTip.SetTip(remove, L.T("toolsPage.remove.tip", "Remove the IDE copy: {0}", tool.Folder));
        remove.Click += (_, _) => _ = actions.Remove(tool);
        return remove;
    }

    private static Button LinkButton(string text, string url)
    {
        var link = new Button { Content = text, Classes = { "small" } };
        ToolTip.SetTip(link, url);
        link.Click += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return link;
    }

    /// <summary>Letters for the well-known programs, else the icon of the plugin that asks for the program.</summary>
    private string IconFor(string id, string? pluginId) => id.ToLowerInvariant() switch
    {
        "python" => "PY",
        "node" => "JS",
        "php" => "PHP",
        "composer" => "CO",
        "pwsh" => ">_",
        "cmake" => "CM",
        "ninja" => "NJ",
        "clangd" or CppCompilers.Free => "C++",
        "git" => Icons.Git,
        DotnetTool => "NET",
        _ => pluginId is not null && _tools?.PluginIcon(pluginId) is { Length: > 0 } icon ? icon : Icons.Tools,
    };

    // ---------- The proxy ----------

    /// <summary>The http proxy: applied with Enter or on leaving the field, an address that is not one is said below it.</summary>
    private Control ProxySection(ProxyActions proxy)
    {
        var hint = Details.Caption("");
        var input = _proxyInput;
        input.Text = proxy.Get();
        AutomationProperties.SetName(input, L.T("toolsPage.proxy", "Proxy Server"));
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
                _rebuildLater = true; // the row shows the address
            }
        }

        input.LostFocus += (_, _) =>
        {
            Accept();
            if (_rebuildLater)
            {
                Dispatcher.UIThread.Post(Rebuild);
            }
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                Accept();
            }
        };
        ShowHint(wrong: false);

        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(input);
        section.Children.Add(hint);
        return section;
    }
}
