using System.Collections.Generic;
using System.Runtime.InteropServices;
using Atoll.Core.Localization;

namespace Atoll.Core.Toolchain;

/// <summary>
/// The two C++ compilers the IDE offers on Windows: the free one (llvm-mingw, a portable archive in the
/// IDE's tools folder) is the default; MSVC (Build Tools for Visual Studio) is installed by Microsoft's own
/// installer when a project needs it (Visual Studio solutions, Unreal). A project that names its compiler
/// gets that one; the choice here is for the rest.
/// </summary>
public static class CppCompilers
{
    public const string Free = "llvm-mingw";
    public const string Msvc = "msvc";

    /// <summary>The compiler for projects that do not ask for one, or null when neither is there.</summary>
    /// <param name="choice">The user's choice (<see cref="Settings.AppSettings.CppCompiler"/>), null for automatic.</param>
    public static string? Effective(string? choice, bool hasFree, bool hasMsvc) => choice switch
    {
        Msvc when hasMsvc => Msvc,
        Free when hasFree => Free,
        _ => hasFree ? Free : hasMsvc ? Msvc : null,
    };
}

/// <summary>How the IDE starts Microsoft's Build Tools installer and reads its answer.</summary>
public static class MsvcSetup
{
    /// <summary>The Build Tools 2026 bootstrapper (Microsoft's "stable" channel).</summary>
    public const string BootstrapperUrl = "https://aka.ms/vs/stable/vs_buildtools.exe";

    /// <summary>The terms of Build Tools 2026 and of Visual Studio Community 2026.</summary>
    public const string BuildToolsLicenseUrl = "https://visualstudio.microsoft.com/license-terms/vs2026-ga-diagnostic-buildtools/";
    public const string CommunityLicenseUrl = "https://visualstudio.microsoft.com/license-terms/vs2026-ga-community/";

    /// <summary>
    /// "Desktop development with C++" with its recommended components (MSVC x64/x86, Windows SDK, CMake tools);
    /// on an ARM64 machine also the ARM64 compiler, which that workload does not recommend. No --passive or
    /// --quiet: Microsoft's installer opens with the selection made, the user reads its terms and presses
    /// "Install". --wait: the bootstrapper returns the installer's exit code.
    /// </summary>
    public static IReadOnlyList<string> Arguments(Architecture machine)
    {
        var arguments = new List<string> { "--add", "Microsoft.VisualStudio.Workload.VCTools", "--includeRecommended" };
        if (machine == Architecture.Arm64)
        {
            arguments.AddRange(new[] { "--add", "Microsoft.VisualStudio.Component.VC.Tools.ARM64" });
        }

        arguments.Add("--wait");
        return arguments;
    }

    /// <summary>What an exit code of the installer means (Microsoft's table), as a status line; Success when it worked.</summary>
    public static (bool Success, string Text) Describe(int exitCode) => exitCode switch
    {
        0 => (true, L.T("msvc.installed", "the Microsoft compiler is installed")),
        3010 => (true, L.T("msvc.installedReboot", "the Microsoft compiler is installed — restart the computer before building")),
        1641 => (true, L.T("msvc.installedRebooting", "the Microsoft compiler is installed, the computer is restarting")),
        1602 or 5004 => (false, L.T("msvc.cancelled", "the installation was cancelled")),
        740 => (false, L.T("msvc.needsAdmin", "the installer needs administrator rights")),
        1001 => (false, L.T("msvc.installerRunning", "the Visual Studio Installer is already running — close it and try again")),
        1003 => (false, L.T("msvc.vsBusy", "Visual Studio is busy now — close it and try again")),
        1618 => (false, L.T("msvc.otherInstall", "another installation is in progress — wait for it to finish")),
        5003 => (false, L.T("msvc.noNetwork", "the bootstrapper could not download the installer (no network?)")),
        5007 => (false, L.T("msvc.unsupported", "the computer does not meet the Visual Studio requirements")),
        -1073720687 => (false, L.T("msvc.noConnection", "no connection to Microsoft's servers")),
        _ => (false, L.T("msvc.exitCode", "the installer exited with code {0}; the dd_*.log logs are in the %TEMP% folder", exitCode)),
    };
}
