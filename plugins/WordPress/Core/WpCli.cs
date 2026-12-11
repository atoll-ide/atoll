using System.Collections.Generic;
using System.Text;
using Atoll.Core.Localization;

namespace WordPressPlugin.Core;

/// <summary>A WP-CLI command in the palette: what follows "wp", and whether it changes the site (asked first).</summary>
public sealed record WpCommand(string Id, string Title, IReadOnlyList<string> Arguments, bool Confirm);

/// <summary>The WP-CLI commands the palette offers; anything else goes through "Run a WP-CLI Command…" or a terminal.</summary>
public static class WpCli
{
    public static IReadOnlyList<WpCommand> Commands =>
    [
        new("cacheFlush", L.T("wordpress.wp.cacheFlush", "WordPress: Flush the Object Cache (wp cache flush)"), ["cache", "flush"], false),
        new("rewriteFlush", L.T("wordpress.wp.rewriteFlush", "WordPress: Flush the Permalink Rules (wp rewrite flush)"), ["rewrite", "flush"], false),
        new("transients", L.T("wordpress.wp.transients", "WordPress: Delete Expired Transients (wp transient delete --expired)"), ["transient", "delete", "--expired"], false),
        new("pluginList", L.T("wordpress.wp.pluginList", "WordPress: List Plugins (wp plugin list)"), ["plugin", "list"], false),
        new("themeList", L.T("wordpress.wp.themeList", "WordPress: List Themes (wp theme list)"), ["theme", "list"], false),
        new("coreVersion", L.T("wordpress.wp.coreVersion", "WordPress: Version and Available Updates (wp core check-update)"), ["core", "check-update"], false),
        new("pluginUpdate", L.T("wordpress.wp.pluginUpdate", "WordPress: Update All Plugins (wp plugin update --all)"), ["plugin", "update", "--all"], true),
        new("coreUpdate", L.T("wordpress.wp.coreUpdate", "WordPress: Update WordPress (wp core update)"), ["core", "update"], true),
    ];

    /// <summary>Splits a command line the way a shell would for simple cases: spaces, and quotes around a value with spaces.</summary>
    public static List<string> SplitArguments(string text)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var any = false;
        foreach (var c in text)
        {
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                any = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0 || any)
                {
                    list.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0 || any)
        {
            list.Add(current.ToString());
        }

        return list;
    }
}
