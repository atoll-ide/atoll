using System.IO;
using System.IO.Compression;
using Atoll.Core.Languages;
using Atoll.Languages.Lsp;

namespace Atoll.Languages.Tests;

public sealed class ArchiveHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-host-{Guid.NewGuid():N}");

    public ArchiveHostTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("PSScriptAnalyzer/1.25.0/compatibility_profiles/a.json", true)]
    [InlineData("PSScriptAnalyzer/1.25.0/compatibility_profiles/", true)]
    [InlineData("PSScriptAnalyzer/1.25.0/Settings/x.psd1", false)]
    [InlineData("dxil.dll", true)]
    [InlineData("bin/dxil.dll", false)]
    [InlineData(@"PSScriptAnalyzer\2.0\Compatibility_Profiles\b.json", true)]
    public void Exclude_patterns(string entry, bool excluded)
    {
        Assert.Equal(excluded, ArchiveServer.IsExcluded(entry, new[] { "PSScriptAnalyzer/*/compatibility_profiles", "dxil.dll" }));
    }

    [Fact]
    public void Unpack_skips_excluded_entries_and_keeps_the_rest()
    {
        var zip = Path.Combine(_dir, "a.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "server.exe", "dxil.dll", "Mod/1.0/compatibility_profiles/big.json", "Mod/1.0/rules.dll", "../evil.txt" })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(name);
            }
        }

        var target = Path.Combine(_dir, "out");
        VerifiedDownload.Unpack(zip, ArchiveKind.Zip, target, "server.exe", new[] { "dxil.dll", "Mod/*/compatibility_profiles" });

        Assert.True(File.Exists(Path.Combine(target, "server.exe")));
        Assert.True(File.Exists(Path.Combine(target, "Mod", "1.0", "rules.dll")));
        Assert.False(File.Exists(Path.Combine(target, "dxil.dll")));
        Assert.False(Directory.Exists(Path.Combine(target, "Mod", "1.0", "compatibility_profiles")));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));
    }

    [Fact]
    public void Unpack_over_files_in_use_changes_nothing_and_says_why()
    {
        var zip = Path.Combine(_dir, "b.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "A/a.txt", "B/lib.dll", "server.exe" })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write("new " + name);
            }
        }

        var target = Path.Combine(_dir, "out");
        foreach (var name in new[] { "A/a.txt", "B/lib.dll", "server.exe" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, name))!);
            File.WriteAllText(Path.Combine(target, name), "old");
        }

        // A running server holds its DLL: no delete sharing, so neither the file nor its folder can move.
        using (new FileStream(Path.Combine(target, "B", "lib.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.Throws<IOException>(() => VerifiedDownload.Unpack(zip, ArchiveKind.Zip, target, "server.exe"));
            Assert.Contains("заняты", error.Message);
        }

        foreach (var name in new[] { "A/a.txt", "B/lib.dll", "server.exe" })
        {
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, name)));
        }

        // Once the server is gone, the update goes through.
        VerifiedDownload.Unpack(zip, ArchiveKind.Zip, target, "server.exe");
        Assert.Equal("new B/lib.dll", File.ReadAllText(Path.Combine(target, "B", "lib.dll")));
        Assert.False(Directory.Exists(target + ".old"));
    }

    [Fact]
    public void Host_is_the_first_program_found()
    {
        var program = Path.Combine(_dir, "host.exe");
        File.WriteAllText(program, "");
        Environment.SetEnvironmentVariable("IDE_TEST_HOST_DIR", _dir);

        Assert.Equal(program, ServerInstaller.FindHost(new[] { @"C:\nope\missing.exe", "%IDE_TEST_HOST_DIR%\\host.exe", "cmd.exe" }));
        Assert.Null(ServerInstaller.FindHost(new[] { @"C:\nope\missing.exe", "no-such-program-here.exe" }));
        Assert.EndsWith("cmd.exe", ServerInstaller.FindHost(new[] { "cmd.exe" }), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Archive_with_a_host_starts_through_it()
    {
        var installer = new ServerInstaller(Path.Combine(_dir, "plugins"), Path.Combine(_dir, "packages"), new NodeRuntime(Path.Combine(_dir, "runtime")));
        var definition = new ServerDefinition
        {
            Id = "ps", PluginId = "lang-ps", Languages = { "powershell" },
            Archive = new ArchiveServer
            {
                Package = "pses", Version = "1", Command = "Start.ps1",
                Host = { "no-such-host.exe", "cmd.exe" },
                Args = { "/c", "${serverDir}/Start.ps1" },
            },
        };
        var folder = installer.FolderOf(definition);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Start.ps1"), "");

        var (launch, problem) = installer.FindLaunch(definition);

        Assert.Null(problem);
        Assert.EndsWith("cmd.exe", launch!.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/c", launch.Arguments[0]);
        Assert.EndsWith("Start.ps1", launch.Arguments[1]);
    }
}
