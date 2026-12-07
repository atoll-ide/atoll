using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Atoll.Sdk;
using Atoll.Core.Localization;

namespace GitPlugin.Core;

/// <summary>One line of the file and the commit that last changed it.</summary>
public sealed record BlameLine(int Line, BlameCommit Commit);

public sealed record BlameCommit(string Hash, string Author, string AuthorMail, DateTimeOffset Time, string Summary)
{
    /// <summary>Lines that are only in the editor or the working tree have an all-zero hash.</summary>
    public bool IsUncommitted => Hash.All(c => c == '0');
}

/// <summary>Parses <c>git blame --porcelain</c>: a header per line, commit details the first time a commit appears.</summary>
public static class BlameParser
{
    public static List<BlameLine> Parse(string output)
    {
        var result = new List<BlameLine>();
        var commits = new Dictionary<string, BlameCommit>(StringComparer.Ordinal);
        var lines = output.Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var header = lines[i].Split(' ');
            i++;
            if (header.Length < 3 || header[0].Length < 7 || !int.TryParse(header[2], out var finalLine))
            {
                continue;
            }

            var hash = header[0];
            string author = "", mail = "", summary = "";
            long time = 0;
            var zone = "+0000";
            while (i < lines.Length && !lines[i].StartsWith('\t'))
            {
                var line = lines[i];
                var space = line.IndexOf(' ');
                var key = space < 0 ? line : line[..space];
                var value = space < 0 ? "" : line[(space + 1)..];
                switch (key)
                {
                    case "author": author = value; break;
                    case "author-mail": mail = value.Trim('<', '>'); break;
                    case "author-time": long.TryParse(value, out time); break;
                    case "author-tz": zone = value; break;
                    case "summary": summary = value; break;
                }

                i++;
            }

            i++; // the "\t<content>" line

            if (!commits.TryGetValue(hash, out var commit))
            {
                commit = new BlameCommit(hash, author, mail, ToTime(time, zone), summary);
                commits[hash] = commit;
            }

            result.Add(new BlameLine(finalLine - 1, commit));
        }

        return result;
    }

    private static DateTimeOffset ToTime(long unixSeconds, string zone)
    {
        var offset = TimeSpan.Zero;
        if (zone.Length == 5 && int.TryParse(zone[1..3], out var hours) && int.TryParse(zone[3..], out var minutes))
        {
            offset = new TimeSpan(hours, minutes, 0) * (zone[0] == '-' ? -1 : 1);
        }

        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset);
    }

    /// <summary>
    /// Consecutive lines of the same commit as one note: "12.11.2026 Ivan Buttsev"; the tooltip has the
    /// hash, mail, time and summary; age 0 for the newest commit of the file, 1 for the oldest.
    /// </summary>
    public static List<LineAnnotation> ToAnnotations(IReadOnlyList<BlameLine> blame)
    {
        var result = new List<LineAnnotation>();
        var committed = blame.Select(b => b.Commit).Where(c => !c.IsUncommitted).ToList();
        var newest = committed.Count > 0 ? committed.Max(c => c.Time) : DateTimeOffset.Now;
        var oldest = committed.Count > 0 ? committed.Min(c => c.Time) : newest;
        var span = (newest - oldest).TotalSeconds;

        foreach (var line in blame.OrderBy(b => b.Line))
        {
            if (result.Count > 0 && result[^1].Key == line.Commit.Hash && result[^1].StartLine + result[^1].LineCount == line.Line)
            {
                result[^1] = result[^1] with { LineCount = result[^1].LineCount + 1 };
                continue;
            }

            var commit = line.Commit;
            if (commit.IsUncommitted)
            {
                result.Add(new LineAnnotation(line.Line, 1, L.T("git.blame.uncommitted", "Not committed"), L.T("git.blame.uncommitted.tip", "The changes exist only on your side: not committed yet"), commit.Hash, 0));
                continue;
            }

            var age = span <= 0 ? 0 : (newest - commit.Time).TotalSeconds / span;
            var text = $"{commit.Time.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} {commit.Author}";
            var tip = $"{commit.Hash[..Math.Min(10, commit.Hash.Length)]} · {commit.Author}" + (commit.AuthorMail.Length > 0 ? $" <{commit.AuthorMail}>" : "")
                      + L.T("git.blame.tip", "\n{0}\n\n{1}\n\nClick — show the commit", commit.Time.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), commit.Summary);
            result.Add(new LineAnnotation(line.Line, 1, text, tip, commit.Hash, age));
        }

        return result;
    }
}
