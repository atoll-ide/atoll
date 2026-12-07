using System.Text.RegularExpressions;

namespace AgentsPlugin.Chat;

/// <summary>Links to files in an agent's answer: "D:/p/a.cs", "D:/p/a.cs#L12", "D:/p/a.cs#L12-L20", "D:/p/a.cs:12:5".</summary>
public static partial class ChatLinks
{
    /// <summary>The path and the one-based line the link points to (null when it names none).</summary>
    public static (string Path, int? Line) Parse(string link)
    {
        var hash = HashLine().Match(link);
        if (hash.Success)
        {
            return (link[..hash.Index], int.Parse(hash.Groups[1].Value));
        }

        // ":12" or ":12:5" at the end, but not the drive's colon ("D:/").
        var colon = ColonLine().Match(link);
        if (colon.Success && colon.Index > 2)
        {
            return (link[..colon.Index], int.Parse(colon.Groups[1].Value));
        }

        return (link, null);
    }

    [GeneratedRegex(@"#L(\d{1,7})(?:C\d+)?(?:-L?\d+(?:C\d+)?)?$")]
    private static partial Regex HashLine();

    [GeneratedRegex(@":(\d{1,7})(?::\d{1,5})?$")]
    private static partial Regex ColonLine();
}
