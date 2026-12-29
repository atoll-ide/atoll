using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

const string Repository = "https://github.com/atoll-ide/atoll/blob/main/";

// The order of the menu. A page that is not here is an error: nobody would find it.
(string Group, string[] Pages)[] menu =
[
    ("Start", ["index", "first-steps", "keys", "faq"]),
    ("Languages", ["web", "php-wordpress", "python", "csharp", "cpp"]),
    ("Any project", ["run-and-debug"]),
];

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/Site -- <output folder>");
    return 2;
}

var root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(root, "Atoll.slnx")))
{
    root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("Atoll.slnx was not found above the tool.");
}

var guide = Path.Combine(root, "docs", "guide");
var output = Directory.CreateDirectory(args[0]).FullName;
var pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub).Build();
var problems = new List<string>();

var pages = Directory.GetFiles(guide, "*.md").ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => Markdown.Parse(File.ReadAllText(f), pipeline));
var listed = menu.SelectMany(g => g.Pages).ToHashSet();
problems.AddRange(pages.Keys.Except(listed).Select(p => $"{p}.md is not in the menu of tools/Site"));
problems.AddRange(listed.Except(pages.Keys).Select(p => $"{p}.md is in the menu, but there is no such page"));
if (problems.Count > 0)
{
    return Report();
}

var ids = pages.ToDictionary(p => p.Key, p => p.Value.Descendants<HeadingBlock>().Select(h => h.GetAttributes().Id).ToHashSet());
var titles = pages.ToDictionary(p => p.Key, p => p.Value.Descendants<HeadingBlock>().FirstOrDefault(h => h.Level == 1)?.Inline is { } title ? PlainText(title) : "");
problems.AddRange(titles.Where(t => t.Value.Length == 0).Select(t => $"{t.Key}.md has no title"));

foreach (var (name, document) in pages)
{
    foreach (var link in document.Descendants<LinkInline>())
    {
        link.Url = Target(name, link);
    }

    File.WriteAllText(Path.Combine(output, name + ".html"), Page(name, document.ToHtml(pipeline)), new UTF8Encoding(false));
}

File.Copy(Path.Combine(root, "tools", "Site", "site.css"), Path.Combine(output, "site.css"), overwrite: true);
File.Copy(Path.Combine(root, "docs", "atoll-icon.svg"), Path.Combine(output, "atoll-icon.svg"), overwrite: true);
return Report();

int Report()
{
    foreach (var problem in problems)
    {
        Console.Error.WriteLine("error: " + problem);
    }

    if (problems.Count == 0)
    {
        Console.WriteLine($"{pages.Count} pages in {output}");
    }

    return problems.Count == 0 ? 0 : 1;
}

// Pages link to each other as files, so that the guide can be read on GitHub too.
string Target(string page, LinkInline link)
{
    var url = link.Url ?? "";
    if (url.StartsWith("https://", StringComparison.Ordinal))
    {
        return url;
    }

    var parts = url.Split('#', 2);
    var file = parts[0].Length == 0 ? Path.Combine(guide, page + ".md") : Path.GetFullPath(Path.Combine(guide, parts[0]));
    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
    if (relative.StartsWith("../", StringComparison.Ordinal) || !File.Exists(file))
    {
        problems.Add($"{page}.md: \"{url}\" leads nowhere");
        return url;
    }

    if (link.IsImage)
    {
        Directory.CreateDirectory(Path.Combine(output, "images"));
        File.Copy(file, Path.Combine(output, "images", Path.GetFileName(file)), overwrite: true);
        if (string.IsNullOrWhiteSpace(PlainText(link)))
        {
            problems.Add($"{page}.md: the picture \"{url}\" has no description");
        }

        return "images/" + Path.GetFileName(file);
    }

    var to = Path.GetFileNameWithoutExtension(file);
    if (Path.GetDirectoryName(file) != guide)
    {
        return Repository + relative + (parts.Length > 1 ? "#" + parts[1] : "");
    }

    if (parts.Length > 1 && !ids[to].Contains(parts[1]))
    {
        problems.Add($"{page}.md: {to}.md has no heading \"#{parts[1]}\"");
    }

    return to + ".html" + (parts.Length > 1 ? "#" + parts[1] : "");
}

static string PlainText(ContainerInline from) => string.Concat(from.Descendants<Inline>().Select(i => i switch
{
    LiteralInline text => text.Content.ToString(),
    CodeInline code => code.Content,
    _ => "",
}));

string Page(string name, string body)
{
    var nav = new StringBuilder();
    foreach (var (group, names) in menu)
    {
        nav.Append($"<h2>{group}</h2><ul>");
        foreach (var other in names)
        {
            var title = other == "index" ? "Overview" : WebUtility.HtmlEncode(titles[other]);
            nav.Append($"<li><a href=\"{other}.html\"{(other == name ? " aria-current=\"page\"" : "")}>{title}</a></li>");
        }

        nav.Append("</ul>");
    }

    var heading = WebUtility.HtmlEncode(name == "index" ? titles[name] : titles[name] + " · Atoll IDE");
    return $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{heading}</title>
        <meta name="description" content="Atoll, a fast and light IDE for Windows: {WebUtility.HtmlEncode(titles[name])}">
        <meta name="color-scheme" content="dark light">
        <link rel="icon" href="atoll-icon.svg" type="image/svg+xml">
        <link rel="stylesheet" href="site.css">
        </head>
        <body>
        <a class="skip" href="#text">Skip to the text</a>
        <header>
        <a class="name" href="index.html"><img src="atoll-icon.svg" alt="" width="26" height="26">Atoll IDE</a>
        <a href="https://github.com/atoll-ide/atoll">GitHub</a>
        <a class="download" href="https://github.com/atoll-ide/atoll/releases">Download</a>
        </header>
        <div class="sea">
        <nav aria-label="Pages">{nav}</nav>
        <main id="text">
        {body}
        <p class="edit"><a href="{Repository}docs/guide/{name}.md">This page on GitHub</a></p>
        </main>
        </div>
        </body>
        </html>
        """.Replace("\r\n", "\n");
}
