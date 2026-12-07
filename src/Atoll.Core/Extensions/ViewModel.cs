using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Atoll.Core.Localization;

namespace Atoll.Core.Extensions;

/// <summary>
/// A tab of an extension as data: the extension sends JSON ("view/open" result, "view/update"), the IDE
/// draws it with its own controls. Elements are objects with "type"; see docs/extensions.md.
/// </summary>
public abstract record ViewNode;

/// <summary>Children one under another (or side by side). A list or tree as the last child fills the rest of the tab.</summary>
public sealed record StackNode(bool Horizontal, IReadOnlyList<ViewNode> Children) : ViewNode;

/// <summary>Style: normal, title, caption (muted), error, code (monospace).</summary>
public sealed record TextNode(string Text, string Style = TextStyles.Normal) : ViewNode;

/// <summary>Sends "click".</summary>
public sealed record ButtonNode(string Id, string Label, bool Primary, bool Enabled) : ViewNode;

/// <summary>A list (rows without children) or a tree. Sends "select" (row id) and "action" ({ row, action }); a tree also "expand" for rows whose children the extension sends later.</summary>
public sealed record ListNode(string Id, IReadOnlyList<RowNode> Rows, bool IsTree, int Total) : ViewNode;

/// <param name="Description">Muted text after the label.</param>
/// <param name="Badge">A short mark before the label (e.g. "TODO").</param>
/// <param name="HasChildren">Can be expanded although <paramref name="Children"/> is empty: asked for with "expand".</param>
public sealed record RowNode(
    string Id,
    string Label,
    string? Description,
    string? Badge,
    string? ToolTip,
    IReadOnlyList<RowAction> Actions,
    IReadOnlyList<RowNode> Children,
    bool HasChildren,
    bool Expanded);

public sealed record RowAction(string Id, string Label);

/// <summary>One line of text; Enter (or the button) sends "submit" with the text.</summary>
public sealed record InputNode(string Id, string? Placeholder, string Value, string? SubmitLabel) : ViewNode;

/// <summary>Sends "toggle" with true/false.</summary>
public sealed record CheckboxNode(string Id, string Label, bool Checked) : ViewNode;

public sealed record SeparatorNode : ViewNode;

/// <param name="Value">0..1, or null for "busy" without a known amount.</param>
public sealed record ProgressNode(double? Value, string? Label) : ViewNode;

public static class TextStyles
{
    public const string Normal = "normal";
    public const string Title = "title";
    public const string Caption = "caption";
    public const string Error = "error";
    public const string Code = "code";
}

/// <summary>Reads the JSON an extension sends. Never throws: what does not make sense becomes an error text in the tab.</summary>
public static class ViewParser
{
    /// <summary>Rows in all lists and trees of a tab together; more are cut (with a note).</summary>
    public const int MaxRows = 5000;

    public const int MaxDepth = 32;

    public static ViewNode Parse(JsonElement json)
    {
        var budget = new Budget();
        try
        {
            return Node(json, 0, budget);
        }
        catch (InvalidOperationException ex)
        {
            return new TextNode(L.T("view.unreadable", "The tab could not be read: {0}", ex.Message), TextStyles.Error);
        }
    }

    private sealed class Budget
    {
        public int Rows;
    }

    private static ViewNode Node(JsonElement e, int depth, Budget budget)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidOperationException(L.T("view.tooDeep", "nesting deeper than {0}", MaxDepth));
        }

        if (e.ValueKind == JsonValueKind.String)
        {
            return new TextNode(e.GetString() ?? ""); // a bare string is a text
        }

        if (e.ValueKind == JsonValueKind.Array)
        {
            return new StackNode(false, Children(e, depth, budget));
        }

        if (e.ValueKind != JsonValueKind.Object)
        {
            return new TextNode(L.T("view.empty", "Empty tab"), TextStyles.Caption);
        }

        var type = Str(e, "type") ?? "";
        switch (type)
        {
            case "stack":
                return new StackNode(Str(e, "direction") == "horizontal",
                    e.TryGetProperty("children", out var children) ? Children(children, depth, budget) : Array.Empty<ViewNode>());
            case "text":
                var style = Str(e, "style") ?? TextStyles.Normal;
                return new TextNode(Str(e, "text") ?? "", style is TextStyles.Title or TextStyles.Caption or TextStyles.Error or TextStyles.Code ? style : TextStyles.Normal);
            case "button":
                return new ButtonNode(Id(e), Str(e, "label") ?? Id(e), Bool(e, "primary", false), Bool(e, "enabled", true));
            case "list":
            case "tree":
            {
                var source = e.TryGetProperty(type == "list" ? "items" : "nodes", out var items) || e.TryGetProperty("items", out items) ? items : default;
                var total = CountRows(source, 0);
                var rows = Rows(source, depth, budget, allowChildren: type == "tree");
                return new ListNode(Id(e), rows, type == "tree", total);
            }
            case "input":
                return new InputNode(Id(e), Str(e, "placeholder"), Str(e, "value") ?? "", Str(e, "submitLabel"));
            case "checkbox":
                return new CheckboxNode(Id(e), Str(e, "label") ?? "", Bool(e, "checked", false));
            case "separator":
                return new SeparatorNode();
            case "progress":
                double? value = e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? Math.Clamp(v.GetDouble(), 0, 1) : null;
                return new ProgressNode(value, Str(e, "label"));
            default:
                return new TextNode(type.Length == 0 ? L.T("view.noType", "An element without type") : L.T("view.unknownType", "Unknown element “{0}”", type), TextStyles.Error);
        }
    }

    private static IReadOnlyList<ViewNode> Children(JsonElement array, int depth, Budget budget) =>
        array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(c => Node(c, depth + 1, budget)).ToList()
            : Array.Empty<ViewNode>();

    private static IReadOnlyList<RowNode> Rows(JsonElement array, int depth, Budget budget, bool allowChildren)
    {
        if (array.ValueKind != JsonValueKind.Array || depth > MaxDepth)
        {
            return Array.Empty<RowNode>();
        }

        var rows = new List<RowNode>();
        foreach (var item in array.EnumerateArray())
        {
            if (budget.Rows >= MaxRows)
            {
                break;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            budget.Rows++;
            var children = allowChildren && item.TryGetProperty("children", out var c) ? Rows(c, depth + 1, budget, true) : Array.Empty<RowNode>();
            var actions = item.TryGetProperty("actions", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)
                    .Select(x => new RowAction(Id(x), Str(x, "label") ?? Id(x))).ToList()
                : new List<RowAction>();
            rows.Add(new RowNode(
                Id(item),
                Str(item, "label") ?? "",
                Str(item, "description"),
                Str(item, "badge"),
                Str(item, "tooltip"),
                actions,
                children,
                allowChildren && (children.Count > 0 || Bool(item, "hasChildren", false)),
                Bool(item, "expanded", false)));
        }

        return rows;
    }

    private static int CountRows(JsonElement array, int depth)
    {
        if (array.ValueKind != JsonValueKind.Array || depth > MaxDepth)
        {
            return 0;
        }

        var count = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                count += 1 + (item.TryGetProperty("children", out var c) ? CountRows(c, depth + 1) : 0);
            }
        }

        return count;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Id(JsonElement e) =>
        e.TryGetProperty("id", out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        } : "";

    private static bool Bool(JsonElement e, string name, bool fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;
}
