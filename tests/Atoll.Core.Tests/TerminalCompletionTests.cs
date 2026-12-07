using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Atoll.Core.Terminal;
using Xunit;

namespace Atoll.Core.Tests;

public class CommandLineTests
{
    [Fact]
    public void Tokenize_SplitsWords_LastIsCurrent()
    {
        var tokens = CommandLine.Tokenize("git switch fea", ShellKind.PowerShell);
        Assert.Equal(new[] { "git", "switch", "fea" }, tokens.Select(t => t.Text));
    }

    [Fact]
    public void Tokenize_TrailingSpace_GivesEmptyCurrentWord()
    {
        var tokens = CommandLine.Tokenize("cd ", ShellKind.Cmd);
        Assert.Equal("", tokens[^1].Text);
        Assert.Equal(2, tokens.Count);
    }

    [Fact]
    public void Tokenize_Quotes_AndOnlyLastCommand()
    {
        var tokens = CommandLine.Tokenize("echo 1 && cd 'My Fol", ShellKind.PowerShell);
        Assert.Equal(new[] { "cd", "My Fol" }, tokens.Select(t => t.Text));
        Assert.Equal("'My Fol", tokens[^1].Raw);
    }

    [Fact]
    public void Tokenize_PosixEscapedSpace()
    {
        var tokens = CommandLine.Tokenize(@"cd My\ Fol", ShellKind.Posix);
        Assert.Equal("My Fol", tokens[^1].Text);
        Assert.Equal(@"My\ Fol", tokens[^1].Raw);
    }

    [Theory]
    [InlineData("src", ShellKind.PowerShell, "src")]
    [InlineData("My Folder\\", ShellKind.PowerShell, "'My Folder\\'")]
    [InlineData("it's", ShellKind.PowerShell, "'it''s'")]
    [InlineData("My Folder", ShellKind.Cmd, "\"My Folder\"")]
    [InlineData("it's", ShellKind.Posix, "'it'\\''s'")]
    public void Quote_OnlyWhenNeeded(string text, ShellKind shell, string expected)
    {
        Assert.Equal(expected, CommandLine.Quote(text, shell));
    }
}

public sealed class TerminalCompletionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-complete-{Guid.NewGuid():N}");

    private static readonly GitNames Names = new(
        new[] { "main", "feature/login", "fix-typo" },
        new[] { "origin/main", "origin/feature/login", "upstream/dev" },
        new[] { "origin", "upstream" },
        new[] { "v1.0" });

    public TerminalCompletionTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "папка", "вложенная"));
        File.WriteAllText(Path.Combine(_dir, "папка", "файл.txt"), "");
        File.WriteAllText(Path.Combine(_dir, "папка", "файл2.txt"), "");
        Directory.CreateDirectory(Path.Combine(_dir, "src"));
        Directory.CreateDirectory(Path.Combine(_dir, "My Folder"));
        Directory.CreateDirectory(Path.Combine(_dir, ".hidden"));
        File.WriteAllText(Path.Combine(_dir, "package.json"), "");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private Task<CompletionResult> Complete(string line, ShellKind shell = ShellKind.PowerShell, bool force = false) =>
        TerminalCompletion.CompleteAsync(line, _dir, shell, force, _ => Task.FromResult(Names), CancellationToken.None);

    [Fact]
    public async Task Cd_SuggestsFoldersOnly_WithSeparator()
    {
        var result = await Complete("cd па");

        var item = Assert.Single(result.Items);
        Assert.Equal("папка\\", item.InsertText);
        Assert.True(item.IsFolder);
        Assert.Equal(2, result.ReplaceLength);
    }

    [Fact]
    public async Task Cd_IntoFolder_ListsNextLevel_KeepingTypedSeparator()
    {
        var result = await Complete("cd папка/", force: true);

        Assert.Equal(new[] { "папка/вложенная/" }, result.Items.Select(i => i.InsertText)); // cd: no files
    }

    [Fact]
    public async Task OtherCommands_SuggestFilesAndFolders_FoldersFirst()
    {
        var result = await Complete("cat папка\\фа");

        Assert.Equal(new[] { "папка\\файл.txt", "папка\\файл2.txt" }, result.Items.Select(i => i.InsertText));
    }

    [Fact]
    public async Task Paths_WithSpaces_AreQuoted_PerShell()
    {
        Assert.Equal("'My Folder\\'", (await Complete("cd my")).Items.Single().InsertText);
        Assert.Equal("\"My Folder\\\"", (await Complete("cd my", ShellKind.Cmd)).Items.Single().InsertText);
        Assert.Equal("'My Folder/'", (await Complete("cd my", ShellKind.Posix)).Items.Single().InsertText);
    }

    [Fact]
    public async Task HiddenEntries_OnlyWhenWordStartsWithDot()
    {
        Assert.DoesNotContain((await Complete("cd ", force: true)).Items, i => i.Label.StartsWith('.'));
        Assert.Contains((await Complete("cd .h")).Items, i => i.Label == ".hidden\\");
    }

    [Fact]
    public async Task EmptyWord_WithoutForce_SuggestsNothing()
    {
        Assert.Empty((await Complete("cd ")).Items);
    }

    [Fact]
    public async Task GitSwitch_SuggestsBranches_PrefixFirst()
    {
        var result = await Complete("git switch log");

        Assert.Equal(new[] { "feature/login", "origin/feature/login" }, result.Items.Select(i => i.Label));
        Assert.Equal(CompletionKind.Branch, result.Items[0].Kind);
    }

    [Fact]
    public async Task GitFetch_FirstRemote_ThenBranchesOfThatRemote()
    {
        Assert.Equal(new[] { "origin", "upstream" }, (await Complete("git fetch ", force: true)).Items.Select(i => i.Label));
        Assert.Equal(new[] { "feature/login", "main" },
            (await Complete("git fetch origin ", force: true)).Items.Select(i => i.Label));
        Assert.Equal(new[] { "dev" }, (await Complete("git pull upstream d")).Items.Select(i => i.Label));
    }

    [Fact]
    public async Task GitPush_SecondArgument_IsLocalBranch()
    {
        Assert.Equal(new[] { "fix-typo" }, (await Complete("git push origin fi")).Items.Select(i => i.Label));
    }

    [Fact]
    public async Task GitAdd_SuggestsPaths_NotBranches()
    {
        var result = await Complete("git add pack");
        Assert.Equal("package.json", Assert.Single(result.Items).Label);
    }

    [Fact]
    public async Task Options_AreNotCompleted_ButSkippedWhenCountingArguments()
    {
        Assert.Empty((await Complete("git log --on")).Items);
        Assert.Contains((await Complete("git fetch --prune or")).Items, i => i.Label == "origin");
    }

    [Fact]
    public async Task CommandPosition_OnlyPathLikeWords()
    {
        Assert.Empty((await Complete("pa")).Items);
        Assert.NotEmpty((await Complete(".\\pa")).Items);
    }
}

public class ShellIntegrationTests
{
    [Fact]
    public void PowerShell_GetsEncodedScript()
    {
        var profile = new ShellProfile("pwsh", "PowerShell 7", "pwsh.exe", new[] { "-NoLogo" }, ShellKind.PowerShell);
        var (args, _) = ShellIntegration.Prepare(profile);

        Assert.Equal(new[] { "-NoLogo", "-NoExit", "-EncodedCommand" }, args.Take(3));
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(args[3]));
        Assert.Contains("133;B", script);
        Assert.Contains("function global:prompt", script);
    }

    [Fact]
    public void Cmd_And_Bash_GetEnvironment_Wsl_GetsNothing()
    {
        var cmd = ShellIntegration.Prepare(new ShellProfile("cmd", "cmd", "cmd.exe", Array.Empty<string>(), ShellKind.Cmd));
        Assert.Contains("$E]133;B", cmd.Environment["PROMPT"]);

        var bash = ShellIntegration.Prepare(new ShellProfile("gitbash", "Git Bash", "bash.exe", new[] { "--login", "-i" }, ShellKind.Posix));
        Assert.Contains("133;B", bash.Environment["PROMPT_COMMAND"]);
        Assert.Equal(new[] { "--login", "-i" }, bash.Arguments);

        var wsl = ShellIntegration.Prepare(new ShellProfile("wsl", "WSL", "wsl.exe", Array.Empty<string>(), ShellKind.Posix));
        Assert.False(wsl.Environment.ContainsKey("PROMPT_COMMAND"));
    }

    [Theory]
    [InlineData("P;Cwd=D:\\IDE", "D:\\IDE")]
    [InlineData("633;P;Cwd=D:\\IDE\\src", "D:\\IDE\\src")]
    [InlineData("A", null)]
    [InlineData("P;Cwd=", null)]
    public void ParseCwd(string data, string? expected)
    {
        Assert.Equal(expected, ShellIntegration.ParseCwd(data));
    }
}
