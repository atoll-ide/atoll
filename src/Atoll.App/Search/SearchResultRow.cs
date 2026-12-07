using System.IO;
using Avalonia.Media;
using Atoll.App.Workspace;
using Atoll.Core.Search;

namespace Atoll.App.Search;

/// <summary>
/// One row of the project search results: either a file header ("MainWindow.cs  src/Atoll.App  3")
/// or a match inside that file with the found text highlighted.
/// </summary>
public sealed class SearchResultRow
{
    private const int MaxBefore = 30;
    private const int MaxAfter = 80;

    private SearchResultRow(string filePath)
    {
        FilePath = filePath;
        IconBrush = FileIcons.For(filePath);
    }

    public static SearchResultRow ForFile(string filePath, string root, int count)
    {
        var relativeFolder = Path.GetDirectoryName(Path.GetRelativePath(root, filePath)) ?? "";
        return new SearchResultRow(filePath)
        {
            IsFile = true,
            FileName = Path.GetFileName(filePath),
            Folder = relativeFolder,
            CountText = count.ToString(),
        };
    }

    public static SearchResultRow ForMatch(SearchMatch match)
    {
        var line = match.LineText;
        var start = match.Column - 1;
        var before = line[..start].TrimStart();
        if (before.Length > MaxBefore)
        {
            before = "…" + before[^MaxBefore..];
        }

        var after = line[(start + match.Length)..];
        if (after.Length > MaxAfter)
        {
            after = after[..MaxAfter] + "…";
        }

        return new SearchResultRow(match.FilePath)
        {
            Match = match,
            LineNumber = match.Line.ToString(),
            Before = before,
            MatchText = line.Substring(start, match.Length),
            After = after,
        };
    }

    public string FilePath { get; }
    public IBrush IconBrush { get; }
    public bool IsFile { get; private init; }
    public SearchMatch? Match { get; private init; }

    // File header
    public string FileName { get; private init; } = "";
    public string Folder { get; private init; } = "";
    public string CountText { get; private init; } = "";

    // Match line
    public string LineNumber { get; private init; } = "";
    public string Before { get; private init; } = "";
    public string MatchText { get; private init; } = "";
    public string After { get; private init; } = "";
}
