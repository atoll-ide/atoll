using System;
using System.Linq;
using Atoll.Core.Running;
using Xunit;

namespace Atoll.Core.Tests;

/// <summary>Places in source files found in what compilers and runtimes print.</summary>
public class OutputLocationsTests
{
    private const string Folder = @"C:\proj";

    /// <summary>Every path "exists": the parser is tested, not the disk.</summary>
    private static OutputLocation Single(string line) =>
        Assert.Single(OutputLocations.Find(new[] { line }, Folder, _ => true));

    [Fact]
    public void Clang()
    {
        var error = Single(@"C:\proj\src\main.cpp:12:5: error: use of undeclared identifier 'foo'");
        Assert.Equal((@"C:\proj\src\main.cpp", 12, 5, "error"), (error.Path, error.Line, error.Column, error.Severity));
        Assert.Equal("use of undeclared identifier 'foo'", error.Message);
        Assert.True(error.IsError);

        var relative = Single("main.cpp:3:1: warning: unused variable 'x' [-Wunused-variable]");
        Assert.Equal(@"C:\proj\main.cpp", relative.Path);
        Assert.False(relative.IsError);

        Assert.Equal("fatal error", Single(@"src/a.c:1:10: fatal error: 'nope.h' file not found").Severity);
        Assert.Equal(0, Single("a.c:7: error: expected ';'").Column); // gcc without a column
    }

    [Fact]
    public void Msvc_AndCSharp()
    {
        var cl = Single(@"C:\proj\main.cpp(12,5): error C2065: 'foo': undeclared identifier");
        Assert.Equal((12, 5, "error"), (cl.Line, cl.Column, cl.Severity));
        Assert.Equal("'foo': undeclared identifier", cl.Message);

        Assert.Equal(7, Single(@"main.cpp(7): warning C4101: 'x': unreferenced local variable").Line);

        // dotnet build: the project in brackets is not part of the message; MSBuild's "1>" node prefix is skipped.
        var cs = Single(@"C:\proj\Program.cs(3,18): error CS1002: ; expected [C:\proj\app.csproj]");
        Assert.Equal("; expected", cs.Message);
        Assert.Equal(@"C:\proj\Program.cs", Single(@"1>C:\proj\Program.cs(3,18): error CS1002: ; expected").Path);
    }

    [Fact]
    public void Python_Php_Node()
    {
        var python = Single(@"  File ""C:\proj\app.py"", line 4, in <module>");
        Assert.Equal((@"C:\proj\app.py", 4, 0), (python.Path, python.Line, python.Column));

        var php = Single(@"PHP Parse error:  syntax error, unexpected token ""}"" in C:\proj\index.php on line 9");
        Assert.Equal((@"C:\proj\index.php", 9), (php.Path, php.Line));

        var node = Single(@"    at Object.<anonymous> (C:\proj\app.js:3:7)");
        Assert.Equal((@"C:\proj\app.js", 3, 7), (node.Path, node.Line, node.Column));
    }

    [Fact]
    public void NotesSkipped_Repeats_Once_MissingFiles_Dropped()
    {
        var lines = new[]
        {
            "In file included from main.cpp:1:",
            "a.h:2:1: error: unknown type name 'x'",
            "main.cpp:5:3: note: in instantiation of ...",
            "a.h:2:1: error: unknown type name 'x'",
            "Hello, World!",
            "gone.cpp:1:1: error: old file",
            "build: 1 error generated.",
        };
        var found = OutputLocations.Find(lines, Folder, path => !path.EndsWith("gone.cpp", StringComparison.Ordinal));

        Assert.Equal(new[] { @"C:\proj\a.h" }, found.Select(f => f.Path));
        Assert.Equal("a.h:2:1", found[0].ToString());
    }

    [Theory]
    [InlineData("Starting server at http://localhost:8080")]
    [InlineData("12:30:01 INFO ready")]
    [InlineData("C:\\proj> dir")]
    [InlineData("error: no input files")]
    public void PlainLines_AreNotLocations(string line) =>
        Assert.Empty(OutputLocations.Find(new[] { line }, Folder, _ => true));
}
