using System;
using System.IO;
using System.Linq;
using Atoll.Core.Files;
using Atoll.Core.Search;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Tests for the tree listing and the file index on a temporary folder.</summary>
public sealed class DirectoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ide-test-{Guid.NewGuid():N}");

    public DirectoryTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "App"));
        Directory.CreateDirectory(Path.Combine(_root, "node_modules", "lib"));
        Directory.CreateDirectory(Path.Combine(_root, "bin"));
        Directory.CreateDirectory(Path.Combine(_root, "Docs"));

        File.WriteAllText(Path.Combine(_root, "b.txt"), "");
        File.WriteAllText(Path.Combine(_root, "A.txt"), "");
        File.WriteAllText(Path.Combine(_root, "Thumbs.db"), "");
        File.WriteAllText(Path.Combine(_root, "src", "App", "Main.cs"), "");
        File.WriteAllText(Path.Combine(_root, "node_modules", "lib", "index.js"), "");
        File.WriteAllText(Path.Combine(_root, "bin", "app.dll"), "");
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void List_PutsFoldersFirst_SortsByName_SkipsIgnored()
    {
        var names = DirectoryReader.List(_root).Select(e => e.Name).ToList();

        Assert.Equal(new[] { "Docs", "src", "A.txt", "b.txt" }, names);
    }

    [Fact]
    public void List_OfMissingFolder_IsEmpty()
    {
        Assert.Empty(DirectoryReader.List(Path.Combine(_root, "does-not-exist")));
    }

    [Fact]
    public void FileIndex_FindsNestedFiles_AndSkipsIgnoredFolders()
    {
        var files = FileIndex.Build(_root)
            .Select(p => Path.GetRelativePath(_root, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(new[] { "A.txt", "b.txt", "src/App/Main.cs" }, files);
    }
}
