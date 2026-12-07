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
    private readonly Button _refresh = new() { Content = "Обновить" };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private bool _scanning;

    /// <param name="scan">Returns the report; true forces a new search instead of the remembered one.</param>
    public ToolsPage(Func<bool, Task<ToolchainReport>> scan, ToolActions? tools = null, CppActions? cpp = null)
    {
        _scan = scan;
        _tools = tools;
        _cppActions = cpp;
        _summary.Classes.Add("caption");

        var intro = new TextBlock
        {
            Text = "Компиляторы, SDK и программы, которыми IDE собирает и запускает код. "
                   + "Visual Studio не нужна: достаточно Build Tools for Visual Studio и .NET SDK.",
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
            Text = "Инструменты",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        });
        content.Children.Add(intro);
        content.Children.Add(header);
        content.Children.Add(_pluginTools);
        content.Children.Add(_cpp);
        content.Children.Add(_list);
        Content = new ScrollViewer { Content = content };
    }

    public async Task LoadAsync(bool force)
    {
        if (_scanning)
        {
            return;
        }

        _scanning = true;
        _refresh.IsEnabled = false;
        _summary.Text = "Ищу…";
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
            _summary.Text = "Поиск не удался: " + e.Message;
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
        _summary.Text = $"Поиск занял {report.Elapsed.TotalMilliseconds:0} мс";

        AddHeading(".NET");
        AddCard(".NET SDK",
            report.Dotnet is { Versions.Count: > 0 } dotnet ? $"{string.Join(", ", dotnet.Versions)} · {dotnet.Dotnet}" : "Не найден",
            report.CanBuildDotnet ? null : "Нужен для сборки и запуска C#.",
            warn: !report.CanBuildDotnet);

        AddHeading("Программы");
        foreach (var tool in report.Tools)
        {
            var (state, warn) = tool.Problem switch
            {
                ToolProblem.None => ($"{tool.Version} · {tool.Path}", false),
                ToolProblem.StoreAlias => ("Только заглушка Microsoft Store — сама программа не установлена", true),
                ToolProblem.DoesNotStart => ($"Не запускается: {tool.Path}", true),
                _ => ("Не найдено", false),
            };
            AddCard($"{tool.Spec.Name}", state, $"Для чего: {tool.Spec.Purpose}", warn);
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
            _pluginTools.Children.Add(new TextBlock { Text = "Не удалось проверить программы плагинов: " + e.Message, TextWrapping = TextWrapping.Wrap });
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
                CppCompilers.Free => "Свободный (LLVM/Clang + MinGW)" + (choice is null ? " — выбран автоматически" : ""),
                CppCompilers.Msvc => "Компилятор Microsoft (MSVC)" + (choice is null ? " — выбран автоматически" : ""),
                _ => free is null
                    ? "Нет ни одного. Свободный компилятор ставится с плагином C/C++ (включите его на странице «Плагины»), компилятор Microsoft — ниже"
                    : "Нет ни одного — установите свободный компилятор или компилятор Microsoft (ниже)",
            };
            var card = AddCard(_cpp, "Компилятор по умолчанию", state,
                "Для своих проектов. Проект, который требует определённый компилятор (решение Visual Studio, Unreal, " +
                "компилятор в CMakePresets.json), получит свой независимо от этого выбора.", warn: effective is null);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var (id, label, available) in new[]
                     {
                         ((string?)null, "Автоматически", true),
                         (CppCompilers.Free, "Свободный", hasFree),
                         (CppCompilers.Msvc, "Microsoft (MSVC)", hasMsvc),
                     })
            {
                var button = new Button { Content = label, IsEnabled = available || choice == id };
                button.Classes.Add(choice == id ? "primary" : "small");
                if (!available)
                {
                    ToolTip.SetTip(button, "Сначала установите этот компилятор");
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
            var card = AddCard(_cpp, "Компилятор Microsoft (MSVC)",
                report.HasVsWhere
                    ? "Не установлен: установщик Visual Studio есть, но ни Visual Studio, ни Build Tools нет"
                    : "Не установлен",
                "Нужен для проектов Visual Studio (.sln, .vcxproj), Unreal и библиотек, собранных MSVC. Ставится официальным " +
                "установщиком Microsoft (Build Tools for Visual Studio 2026, нагрузка C++), нужны права администратора, " +
                "на диске — несколько гигабайт.\n" +
                "Условия Microsoft: пользоваться Build Tools можно при действующей лицензии Visual Studio. Visual Studio Community " +
                "бесплатна для частных лиц, открытых проектов, учёбы и организаций до 5 человек, кроме крупных (больше 250 " +
                "компьютеров или 1 млн долларов выручки в год) — им нужна Professional или Enterprise.",
                warn: false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            if (_cppActions is { } msvcActions)
            {
                var install = new Button { Content = installing ? "Идёт установка…" : "Установить через установщик Microsoft…", IsEnabled = !installing };
                install.Classes.Add("small");
                install.Click += (_, _) => _ = msvcActions.InstallMsvc();
                buttons.Children.Add(install);
            }

            buttons.Children.Add(LinkButton("Условия Build Tools", MsvcSetup.BuildToolsLicenseUrl));
            buttons.Children.Add(LinkButton("Условия Community", MsvcSetup.CommunityLicenseUrl));
            card.Children.Add(buttons);
        }

        foreach (var vs in report.VisualStudio)
        {
            AddInstance(_cpp, vs, report);
        }

        if (report.VisualStudio.Count > 0 || report.WindowsSdk is not null)
        {
            AddCard(_cpp, "Windows SDK",
                report.WindowsSdk is { } sdk ? $"{string.Join(", ", sdk.Versions)} · {sdk.Root}" : "Не найден",
                report.WindowsSdk is null ? "Нужен компилятору Microsoft; ставится вместе с нагрузкой C++ в Build Tools." : null,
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
        _pluginTools.Children.Add(Heading("Для языковых плагинов", first: true));
        // The free C++ compiler is shown in the C++ section, next to MSVC and the default choice.
        foreach (var status in view.Declared.Where(s => s.Definition.Id != CppCompilers.Free)
                     .OrderBy(s => s.Definition.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            AddToolCard(_pluginTools, status, view, actions);
        }

        foreach (var tool in view.Orphans)
        {
            var card = AddCard(_pluginTools, tool.Name, $"{tool.Version} · копия IDE · {tool.Executable}",
                "Ни один включённый плагин её не просит; она остаётся в PATH терминалов IDE, пока её не удалить.", warn: false);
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
            ToolSource.Ide => ($"{status.Version} · копия IDE · {status.Path}", false),
            ToolSource.System => ($"{status.Version} · {status.Path}", false),
            _ when status.SystemTooOld => ($"На компьютере {status.SystemCopy!.Version}, нужен {definition.MinVersion} или новее", true),
            _ when status.SystemCopy is { Problem: ToolProblem.StoreAlias } => ("Только заглушка Microsoft Store — сама программа не установлена", true),
            _ => ("Не найдено", true),
        };

        var hint = $"Нужна плагину «{actions.PluginName(definition.PluginId)}»"
                   + (definition.Requires.Count > 0 ? $" · работает через {string.Join(", ", definition.Requires.Select(r => view.NameOf(r)))}" : "")
                   + (status.Source == ToolSource.Ide && status.SystemCopy is { IsUsable: true } system ? $" · на компьютере есть {system.Version}, IDE использует свою копию" : "")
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
                    Content = installing ? "Устанавливается…" : $"Установить {definition.Version}" + (size > 0 ? $" (≈ {actions.Size(size)})" : ""),
                    IsEnabled = !installing,
                };
                install.Classes.Add(status.IsUsable ? "small" : "primary");
                ToolTip.SetTip(install, status.IsUsable
                    ? "Поставить отдельную копию в папку IDE: её увидят только процессы IDE, программа на компьютере не меняется."
                    : "Скачать переносной архив в папку IDE (проверка SHA-256). Права администратора не нужны, системный PATH не меняется.");
                install.Click += (_, _) =>
                {
                    install.IsEnabled = false;
                    install.Content = "Устанавливается…";
                    _ = actions.Install(definition);
                };
                buttons.Children.Add(install);
            }
            else
            {
                var none = new TextBlock { Text = "IDE не скачивает эту программу для этой системы.", TextWrapping = TextWrapping.Wrap };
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
            var link = new Button { Content = "Лицензия" };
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
        var remove = new Button { Content = "Удалить" };
        remove.Classes.Add("small");
        ToolTip.SetTip(remove, $"Удалить копию IDE: {tool.Folder}");
        remove.Click += (_, _) => _ = actions.Remove(tool);
        return remove;
    }

    private static void AddInstance(Panel target, VsInstance vs, ToolchainReport report)
    {
        var lines = new List<string> { $"{vs.Version} · {vs.Path}" };
        lines.Add(vs.Msvc is { } msvc ? $"MSVC {msvc.Version}: {msvc.Compiler}" : "Компилятор C++ (MSVC) не установлен");
        lines.Add(vs.MsBuild is { } msbuild ? $"MSBuild: {msbuild}" : "MSBuild не найден");
        string? hint = !vs.IsComplete
            ? "Установка не завершена или повреждена: откройте Visual Studio Installer и выберите «Исправить»."
            : vs.Msvc is null ? "Добавьте в Visual Studio Installer нагрузку «Разработка классических приложений на C++»." : null;

        var card = AddCard(target, vs.Name + (vs.IsPrerelease ? " (предварительная)" : ""), string.Join("\n", lines), hint, warn: hint is not null);
        if (vs == report.CppInstance && vs.VcVarsAll is { } vcvars)
        {
            var result = new TextBlock { TextWrapping = TextWrapping.Wrap };
            result.Classes.Add("caption");
            var check = new Button { Content = "Проверить окружение компилятора", HorizontalAlignment = HorizontalAlignment.Left };
            check.Classes.Add("small");
            ToolTip.SetTip(check, "Запускает vcvarsall.bat, как Developer Command Prompt, и показывает, что он настроил.");
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                result.Text = "Запускаю vcvarsall.bat…";
                var clock = Stopwatch.StartNew();
                var arch = VisualStudioLocator.VcVarsArchitecture(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
                var env = await Task.Run(() => DevEnvironment.CaptureAsync(ToolchainLookup.System, vcvars, arch));
                result.Text = env.Environment is { } e
                    ? $"Готово за {clock.Elapsed.TotalSeconds:0.0} с ({arch}): изменено переменных — {e.Changed.Count}"
                      + (e.Changed.TryGetValue("VCToolsVersion", out var ver) ? $", VCToolsVersion {ver}" : "")
                      + (e.Changed.TryGetValue("WindowsSDKVersion", out var sdk) ? $", Windows SDK {sdk.TrimEnd('\\')}" : "")
                    : $"Ошибка: {env.Error}";
                check.IsEnabled = true;
            };
            card.Children.Add(check);
            card.Children.Add(result);
        }
    }

    private void AddHeading(string title) => _list.Children.Add(Heading(title, first: _list.Children.Count == 0));

    private static TextBlock Heading(string title, bool first) => new()
    {
        Text = title,
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, first ? 0 : 14, 0, 0),
    };

    private StackPanel AddCard(string title, string state, string? hint, bool warn) => AddCard(_list, title, state, hint, warn);

    private static StackPanel AddCard(Panel list, string title, string state, string? hint, bool warn)
    {
        var info = new StackPanel { Spacing = 4 };
        info.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 14 });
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
