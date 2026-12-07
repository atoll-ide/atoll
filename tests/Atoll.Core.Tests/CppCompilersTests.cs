using System;
using System.IO;
using System.Runtime.InteropServices;
using Atoll.Core.Toolchain;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>The default C++ compiler, Microsoft's installer command line and answers, signature checks.</summary>
public class CppCompilersTests
{
    [Theory]
    [InlineData(null, true, true, CppCompilers.Free)]   // automatic: the free one first
    [InlineData(null, false, true, CppCompilers.Msvc)]
    [InlineData(null, false, false, null)]
    [InlineData(CppCompilers.Msvc, true, true, CppCompilers.Msvc)]
    [InlineData(CppCompilers.Msvc, true, false, CppCompilers.Free)] // chosen, but removed since: what is there
    [InlineData(CppCompilers.Free, false, true, CppCompilers.Msvc)]
    [InlineData("gcc-from-nowhere", true, false, CppCompilers.Free)]
    public void Effective(string? choice, bool hasFree, bool hasMsvc, string? expected) =>
        Assert.Equal(expected, CppCompilers.Effective(choice, hasFree, hasMsvc));

    [Fact]
    public void Msvc_Arguments_OpenTheInstallerWithCppSelected()
    {
        var x64 = MsvcSetup.Arguments(Architecture.X64);
        Assert.Equal(new[] { "--add", "Microsoft.VisualStudio.Workload.VCTools", "--includeRecommended", "--wait" }, x64);
        Assert.DoesNotContain("--passive", x64); // the user sees Microsoft's terms and presses "Install"
        Assert.DoesNotContain("--quiet", x64);
        Assert.Contains("Microsoft.VisualStudio.Component.VC.Tools.ARM64", MsvcSetup.Arguments(Architecture.Arm64));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(1602, false)]
    [InlineData(5004, false)]
    [InlineData(740, false)]
    [InlineData(1603, false)]
    public void Msvc_ExitCodes(int code, bool success)
    {
        var (ok, text) = MsvcSetup.Describe(code);
        Assert.Equal(success, ok);
        Assert.False(string.IsNullOrWhiteSpace(text));
        if (code == 3010)
        {
            Assert.Contains("restart the computer", text);
        }
    }

    [Fact]
    public void Authenticode_UnsignedFile_IsRefused()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), $"atoll-unsigned-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(path, new byte[] { 0x4D, 0x5A, 0, 0 });
        try
        {
            Assert.NotNull(Authenticode.Check(path, "Microsoft Corporation"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Authenticode_MicrosoftSignedProgram_Passes()
    {
        // The dotnet host that runs these tests is signed by Microsoft (skipped where it is not installed there).
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(dotnet))
        {
            return;
        }

        Assert.Null(Authenticode.Check(dotnet, "Microsoft Corporation"));
        Assert.NotNull(Authenticode.Check(dotnet, "Someone Else Ltd"));
    }
}
