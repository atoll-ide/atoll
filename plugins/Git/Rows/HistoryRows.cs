using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using GitPlugin.Core;

namespace GitPlugin.Rows;

/// <summary>Colors of the git views: graph lanes, ref labels, file statuses.</summary>
public static class GitColors
{
    /// <summary>Lane colors of the commit graph, index = <see cref="GraphRow.NodeColor"/>.</summary>
    public static readonly IBrush[] Lanes =
    {
        Brush("#7B93FF"), Brush("#73C991"), Brush("#E2C08D"), Brush("#D670D6"),
        Brush("#4FC1FF"), Brush("#F1897F"), Brush("#9CDCFE"), Brush("#C3E88D"),
    };

    public static readonly IBrush HeadLabel = Brush("#7B93FF");
    public static readonly IBrush LocalLabel = Brush("#73C991");
    public static readonly IBrush RemoteLabel = Brush("#4FC1FF");
    public static readonly IBrush TagLabel = Brush("#E2C08D");
    public static readonly IBrush LabelText = Brush("#16171D");

    public static readonly IBrush Modified = Brush("#E2C08D");
    public static readonly IBrush Added = Brush("#73C991");
    public static readonly IBrush Deleted = Brush("#F14C4C");
    public static readonly IBrush Renamed = Brush("#4FC1FF");

    public static IBrush ForStatus(char status) => status switch
    {
        'A' => Added,
        'D' => Deleted,
        'R' or 'C' => Renamed,
        _ => Modified
    };

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}

/// <summary>A colored label next to a commit: branch, remote branch, tag or HEAD.</summary>
public sealed record RefLabel(string Text, IBrush Background, string Tip)
{
    public IBrush Foreground => GitColors.LabelText;

    public static RefLabel From(GitRef r) => r.Kind switch
    {
        GitRefKind.Head => new RefLabel("HEAD", GitColors.HeadLabel, "Отсоединённый HEAD: вы здесь"),
        GitRefKind.LocalBranch when r.IsHead => new RefLabel(r.Name, GitColors.HeadLabel, "Текущая ветка: вы здесь"),
        GitRefKind.LocalBranch => new RefLabel(r.Name, GitColors.LocalLabel, "Локальная ветка"),
        GitRefKind.RemoteBranch => new RefLabel(r.Name, GitColors.RemoteLabel, "Ветка на сервере"),
        _ => new RefLabel(r.Name, GitColors.TagLabel, "Тег"),
    };
}

/// <summary>One row of the history view.</summary>
public sealed class CommitRow
{
    public CommitRow(GitCommit commit, GraphRow? graph, double graphWidth)
    {
        Commit = commit;
        Graph = graph;
        GraphWidth = graphWidth;
        Labels = commit.Refs.Select(RefLabel.From).ToList();
        DateText = FormatDate(commit.Time);
    }

    public GitCommit Commit { get; }

    /// <summary>Null when the list is filtered: a graph of a filtered list would be misleading.</summary>
    public GraphRow? Graph { get; }

    /// <summary>Same for all rows, so the messages line up.</summary>
    public double GraphWidth { get; }

    public IReadOnlyList<RefLabel> Labels { get; }
    public bool HasLabels => Labels.Count > 0;
    public string Subject => Commit.Subject;
    public string Author => Commit.Author;
    public string DateText { get; }
    public string ShortHash => Commit.ShortHash;
    public FontWeight Weight => Commit.IsHead ? FontWeight.SemiBold : FontWeight.Normal;

    public static string FormatDate(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today) return $"сегодня {local:HH:mm}";
        if (local.Date == today.AddDays(-1)) return $"вчера {local:HH:mm}";
        return local.ToString("dd.MM.yyyy HH:mm");
    }
}

/// <summary>A file changed by the selected commit.</summary>
public sealed class CommitFileRow
{
    public CommitFileRow(GitCommitFile file)
    {
        File = file;
        StatusLetter = file.Status.ToString();
        StatusBrush = GitColors.ForStatus(file.Status);
        FileName = Path.GetFileName(file.Path);
        var folder = Path.GetDirectoryName(file.Path.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        Folder = file.OldPath is null ? folder : $"← {file.OldPath}";
    }

    public GitCommitFile File { get; }
    public string StatusLetter { get; }
    public IBrush StatusBrush { get; }
    public string FileName { get; }
    public string Folder { get; }
}

/// <summary>A row of the branch list: a group header or a branch.</summary>
public sealed class BranchRow
{
    private BranchRow() { }

    public static BranchRow Header(string text) => new() { IsHeader = true, Name = text };

    public static BranchRow For(GitBranch branch)
    {
        var track = branch switch
        {
            { UpstreamGone: true } => "удалена на сервере",
            { Ahead: > 0, Behind: > 0 } => $"↑{branch.Ahead} ↓{branch.Behind}",
            { Ahead: > 0 } => $"↑{branch.Ahead}",
            { Behind: > 0 } => $"↓{branch.Behind}",
            _ => ""
        };

        return new BranchRow
        {
            Branch = branch,
            Name = branch.Name,
            TrackText = track,
            Marker = branch.IsCurrent ? "●" : "",
            Weight = branch.IsCurrent ? FontWeight.SemiBold : FontWeight.Normal,
            CanEdit = !branch.IsRemote,
        };
    }

    public bool IsHeader { get; private init; }
    public GitBranch? Branch { get; private init; }
    public string Name { get; private init; } = "";
    public string TrackText { get; private init; } = "";
    public string Marker { get; private init; } = "";
    public FontWeight Weight { get; private init; } = FontWeight.Normal;

    /// <summary>Only local branches can be renamed or deleted from here.</summary>
    public bool CanEdit { get; private init; }
}
