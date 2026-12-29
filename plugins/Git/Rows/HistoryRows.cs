using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using GitPlugin.Core;
using GitPlugin.Views;
using Atoll.Core.Localization;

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

internal static class SpokenRows
{
    public static string Join(params string[] parts) => string.Join(", ", parts.Where(p => p.Length > 0));
}

/// <summary>A colored label next to a commit: branch, remote branch, tag or HEAD.</summary>
public sealed record RefLabel(string Text, IBrush Background, string Tip)
{
    public IBrush Foreground => GitColors.LabelText;

    public static RefLabel From(GitRef r) => r.Kind switch
    {
        GitRefKind.Head => new RefLabel("HEAD", GitColors.HeadLabel, L.T("git.ref.detached", "Detached HEAD: you are here")),
        GitRefKind.LocalBranch when r.IsHead => new RefLabel(r.Name, GitColors.HeadLabel, L.T("git.ref.current", "The current branch: you are here")),
        GitRefKind.LocalBranch => new RefLabel(r.Name, GitColors.LocalLabel, L.T("git.ref.local", "Local branch")),
        GitRefKind.RemoteBranch => new RefLabel(r.Name, GitColors.RemoteLabel, L.T("git.ref.remote", "Branch on the server")),
        _ => new RefLabel(r.Name, GitColors.TagLabel, L.T("git.ref.tag", "Tag")),
    };
}

/// <summary>One row of the history view.</summary>
public sealed class CommitRow : ISpokenRow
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
    public string Spoken => SpokenRows.Join([Subject, .. Labels.Select(l => l.Text), Author, DateText]);
    public FontWeight Weight => Commit.IsHead ? FontWeight.SemiBold : FontWeight.Normal;

    public static string FormatDate(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today) return L.T("git.date.today", "today {0:HH:mm}", local);
        if (local.Date == today.AddDays(-1)) return L.T("git.date.yesterday", "yesterday {0:HH:mm}", local);
        return local.ToString("dd.MM.yyyy HH:mm");
    }
}

/// <summary>A file changed by the selected commit.</summary>
public sealed class CommitFileRow : ISpokenRow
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
    public string Spoken => SpokenRows.Join(FileName, GitChangeRow.StatusName(File.Status), Folder);
    public string StatusLetter { get; }
    public IBrush StatusBrush { get; }
    public string FileName { get; }
    public string Folder { get; }
}

/// <summary>A row of the branch list: a group header or a branch.</summary>
public sealed class BranchRow : ISpokenRow
{
    private BranchRow() { }

    public static BranchRow Header(string text) => new() { IsHeader = true, Name = text };

    public static BranchRow For(GitBranch branch)
    {
        var track = branch switch
        {
            { UpstreamGone: true } => L.T("git.branch.gone", "deleted on the server"),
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
            IsCurrent = branch.IsCurrent,
            Weight = branch.IsCurrent ? FontWeight.SemiBold : FontWeight.Normal,
            CanEdit = !branch.IsRemote,
        };
    }

    public string Spoken => SpokenRows.Join(Name, IsCurrent ? L.T("git.branch.current", "current") : "",
        Branch is { Ahead: > 0 } or { Behind: > 0 } ? L.T("git.sync.tip", "Commits to send: {0} · to get: {1}", Branch.Ahead, Branch.Behind) : TrackText);

    public bool IsHeader { get; private init; }
    public GitBranch? Branch { get; private init; }
    public string Name { get; private init; } = "";
    public string TrackText { get; private init; } = "";
    /// <summary>The checked-out branch: a dot in front of it.</summary>
    public bool IsCurrent { get; private init; }
    public FontWeight Weight { get; private init; } = FontWeight.Normal;

    /// <summary>Only local branches can be renamed or deleted from here.</summary>
    public bool CanEdit { get; private init; }
}
