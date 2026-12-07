using System.Collections.Generic;
using System.Text.RegularExpressions;
using Atoll.Core.Localization;

namespace AgentsPlugin.Chat;

/// <summary>One usage window of the subscription: what is left and when it starts over.</summary>
/// <param name="Label">"5 часов", "Неделя".</param>
/// <param name="Resets">"в 19:24" or "3 дек. в 22:58", or null when unknown.</param>
public sealed record LimitWindow(string Label, int PercentLeft, string? Resets);

/// <summary>
/// What is left of the user's plan, as Codex's adapter reports it in its "/status" answer (handled by the
/// adapter itself, no model is asked): "**codex 5h limit:** 76% left (resets 19:24)", "**codex Weekly
/// limit:** 91% left (resets 22:58 on 3 дек.)", "**codex Credits:** 0". Checked with codex-acp 2.12.1.
/// </summary>
public sealed partial record AgentLimits(IReadOnlyList<LimitWindow> Windows, string? Credits)
{
    /// <summary>The smallest share left of all windows (what runs out first), or null without windows.</summary>
    public int? LeastLeft
    {
        get
        {
            int? least = null;
            foreach (var window in Windows)
            {
                least = least is { } l && l <= window.PercentLeft ? l : window.PercentLeft;
            }

            return least;
        }
    }

    /// <summary>The limits in a "/status" answer, or null when it has none ("data not available yet").</summary>
    public static AgentLimits? ParseStatus(string text)
    {
        var windows = new List<LimitWindow>();
        string? credits = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (Window().Match(line) is { Success: true } window)
            {
                var name = window.Groups["name"].Value.Trim();
                var label = LabelOf(window.Groups["label"].Value);
                if (name.Length > 0 && name != "codex")
                {
                    label += $" ({name})";
                }

                var time = window.Groups["time"].Value;
                var date = window.Groups["date"].Value.Trim();
                var resets = time.Length == 0 ? null : date.Length == 0 ? L.T("agents.limits.at", "at {0}", time) : L.T("agents.limits.onAt", "{0} at {1}", date, time);
                windows.Add(new LimitWindow(label, int.Parse(window.Groups["left"].Value), resets));
            }
            else if (CreditsLine().Match(line) is { Success: true } found)
            {
                credits = found.Groups["value"].Value.Trim();
            }
        }

        return windows.Count == 0 && credits is null ? null : new AgentLimits(windows, credits);
    }

    /// <summary>"5h limit" → "5 hours", "Weekly limit" → "Week", "3d limit" → "3 days", "30m limit" → "30 minutes" (in the UI language).</summary>
    private static string LabelOf(string label)
    {
        if (label.StartsWith("Weekly", System.StringComparison.Ordinal))
        {
            return L.T("agents.limits.week", "Week");
        }

        if (Amount().Match(label) is { Success: true } amount)
        {
            var n = int.Parse(amount.Groups["n"].Value);
            return amount.Groups["unit"].Value switch
            {
                "h" => L.Plural("agents.limits.hours", n, "{0} hour", "{0} hours"),
                "d" => L.Plural("agents.limits.days", n, "{0} day", "{0} days"),
                _ => L.Plural("agents.limits.minutes", n, "{0} minute", "{0} minutes"),
            };
        }

        return L.T("agents.limits.limit", "Limit");
    }

    [GeneratedRegex(@"^\*\*(?<name>.*?)\s*(?<label>\d+[hmd] limit|Weekly limit|Limit):\*\*\s*(?<left>\d{1,3})% left(?:\s*\(resets (?<time>\d{1,2}:\d{2})(?: on (?<date>[^)]+))?\))?")]
    private static partial Regex Window();

    [GeneratedRegex(@"^\*\*(?:.*?\s)?Credits:\*\*\s*(?<value>.+)$")]
    private static partial Regex CreditsLine();

    [GeneratedRegex(@"^(?<n>\d+)(?<unit>[hmd])")]
    private static partial Regex Amount();
}
