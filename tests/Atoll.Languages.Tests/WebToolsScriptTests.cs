using System.IO;
using System.Text.Json;
using Atoll.Core.Rpc;

namespace Atoll.Languages.Tests;

/// <summary>The Prettier server of the web-tools plugin as a real process, with stand-ins for Prettier itself.</summary>
public sealed class WebToolsScriptTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("atoll-prettier").FullName;

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(100); // the process is still leaving its folder
            }
        }
    }

    private static string? Node() => Lsp.ServerInstaller.FindHost([OperatingSystem.IsWindows() ? "node.exe" : "node"]);

    /// <summary>A "prettier" that doubles the indentation and signs the first line.</summary>
    private static void FakePrettier(string modules, string name)
    {
        var package = Path.Combine(modules, "node_modules", "prettier");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "package.json"), """{ "name": "prettier", "main": "index.js" }""");
        File.WriteAllText(Path.Combine(package, "index.js"), $$"""
            module.exports = {
              clearConfigCache() { console.log('printed by a plugin'); },
              resolveConfig: async () => ({}),
              getFileInfo: async (file, o) => ({ ignored: !!o.ignorePath && file.includes('ignored'), inferredParser: file.endsWith('.txt') ? null : 'x' }),
              format: async (text, o) => {
                if (text.includes('broken')) throw new Error('Unexpected token (1:2)\n> 1 | broken');
                return text.replace(/^first.*/, 'first by {{name}}').replace(/^ /gm, '  ');
              },
            };
            """);
    }

    [Fact]
    public async Task Formats_with_the_projects_copy_keeps_line_breaks_and_changes_only_the_lines_that_differ()
    {
        if (Node() is not { } node)
        {
            return; // CI has it; without Node.js there is nothing to run the script with
        }

        var project = Path.Combine(_folder, "outside", "project");
        var own = Path.Combine(_folder, "ide");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        FakePrettier(own, "the IDE");
        FakePrettier(Path.Combine(_folder, "outside"), "a folder above the project");
        File.WriteAllText(Path.Combine(project, ".prettierignore"), "ignored.js");

        var script = Path.Combine(LanguagePackTests.RepoRoot(), "plugins", "web-tools", "server", "prettier-server.js");
        using var server = RpcConnection.Start(node, [script, own], project);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await server.RequestAsync("initialize", new { }, timeout.Token);

        var edits = await FormatAsync("src/a.js", "first\r\nsame\r\n two\r\nlast\r\n");
        Assert.Equal(["first by the IDE\r\n", "  two\r\n"], edits.EnumerateArray().Select(e => e.GetProperty("newText").GetString()));
        Assert.Equal(2, edits[1].GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());

        FakePrettier(project, "the project"); // npm install while the IDE is open
        Assert.Equal("first by the project\n", (await FormatAsync("src/b.js", "first\nx"))[0].GetProperty("newText").GetString());

        Assert.Equal(0, (await FormatAsync("src/ignored.js", "first\n")).GetArrayLength());
        Assert.Equal(JsonValueKind.Null, (await FormatAsync("src/a.txt", "first\n")).ValueKind); // left to another formatter
        var error = await Assert.ThrowsAsync<RpcException>(() => FormatAsync("src/c.js", "broken"));
        Assert.Equal("Unexpected token (1:2)", error.Message);
        await server.StopAsync(TimeSpan.FromSeconds(2));

        Task<JsonElement> FormatAsync(string file, string text)
        {
            var uri = new Uri(Path.Combine(project, file)).AbsoluteUri;
            server.Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "javascript", version = 1, text } });
            return server.RequestAsync("textDocument/formatting", new { textDocument = new { uri } }, timeout.Token);
        }
    }
}
