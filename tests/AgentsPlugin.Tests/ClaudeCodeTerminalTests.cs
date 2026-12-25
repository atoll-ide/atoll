using System.Reflection;
using Atoll.Sdk;

namespace AgentsPlugin.Tests;

/// <summary>The Claude Code tab: one per folder, a new one after it is closed, and the MCP file gone with it.</summary>
public sealed class ClaudeCodeTerminalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-claude-{Guid.NewGuid():N}");

    public ClaudeCodeTerminalTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Opens_again_after_its_tab_is_closed()
    {
        var host = DispatchProxy.Create<IIdeHost, FakeHost>();
        var fake = (FakeHost)(object)host;
        fake.Folder = _dir;
        var mcp = Path.Combine(_dir, "claude-code-mcp.json");
        var claude = new ClaudeCodeTerminal(host, () => "C:/bin/claude.exe", _ =>
        {
            File.WriteAllText(mcp, "{}");
            return mcp;
        });

        await claude.OpenAsync();
        await claude.OpenAsync();
        var first = Assert.Single(fake.Tabs); // still running: shown, not started twice
        Assert.Equal(1, first.Activated);
        Assert.True(File.Exists(mcp));

        first.Close();
        Assert.False(File.Exists(mcp)); // it holds filled-in values, keys among them

        await claude.OpenAsync();
        Assert.Equal(2, fake.Tabs.Count);
        Assert.True(File.Exists(mcp));
    }

    internal sealed class FakeTab : ITerminalTab
    {
        public int Activated { get; private set; }

        public bool HasExited { get; private set; }

        public event Action<int>? Exited;

        public void Activate() => Activated++;

        public void Close()
        {
            HasExited = true;
            Exited?.Invoke(int.MinValue);
        }
    }

    public class FakeHost : DispatchProxy
    {
        public string Folder { get; set; } = "";

        internal List<FakeTab> Tabs { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_" + nameof(IIdeHost.RootFolder):
                    return Folder;
                case nameof(IIdeHost.IsTrusted):
                    return true;
                case nameof(IIdeHost.SetStatus):
                    return null;
                case nameof(IIdeHost.OpenTerminal):
                    Tabs.Add(new FakeTab());
                    return Tabs[^1];
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }
}
