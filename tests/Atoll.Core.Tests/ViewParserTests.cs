using System.Text.Json;
using Atoll.Core.Extensions;
using Xunit;

namespace Atoll.Core.Tests;

public class ViewParserTests
{
    private static ViewNode Parse(string json) => ViewParser.Parse(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Reads_every_element()
    {
        var node = Parse("""
            { "type": "stack", "children": [
                { "type": "text", "text": "TODO", "style": "title" },
                { "type": "input", "id": "filter", "placeholder": "Фильтр", "value": "fix" },
                { "type": "stack", "direction": "horizontal", "children": [
                    { "type": "button", "id": "refresh", "label": "Обновить", "primary": true },
                    { "type": "checkbox", "id": "fixme", "label": "FIXME", "checked": true } ] },
                { "type": "progress", "value": 1.5, "label": "Поиск" },
                { "type": "separator" },
                { "type": "list", "id": "items", "items": [
                    { "id": 7, "label": "a.cs:3", "description": "починить", "badge": "TODO", "actions": [ { "id": "open", "label": "Открыть" } ] } ] }
            ] }
            """);

        var stack = Assert.IsType<StackNode>(node);
        Assert.False(stack.Horizontal);
        Assert.Equal(new TextNode("TODO", TextStyles.Title), stack.Children[0]);
        Assert.Equal(new InputNode("filter", "Фильтр", "fix", null), stack.Children[1]);
        var row = Assert.IsType<StackNode>(stack.Children[2]);
        Assert.True(row.Horizontal);
        Assert.Equal(new ButtonNode("refresh", "Обновить", true, true), row.Children[0]);
        Assert.Equal(new CheckboxNode("fixme", "FIXME", true), row.Children[1]);
        Assert.Equal(new ProgressNode(1, "Поиск"), stack.Children[3]);
        Assert.IsType<SeparatorNode>(stack.Children[4]);
        var list = Assert.IsType<ListNode>(stack.Children[5]);
        Assert.False(list.IsTree);
        var item = Assert.Single(list.Rows);
        Assert.Equal("7", item.Id);
        Assert.Equal("TODO", item.Badge);
        Assert.Equal(new RowAction("open", "Открыть"), Assert.Single(item.Actions));
        Assert.False(item.HasChildren);
    }

    [Fact]
    public void A_tree_has_children_now_or_later()
    {
        var node = Parse("""
            { "type": "tree", "id": "files", "nodes": [
                { "id": "src", "label": "src", "expanded": true, "children": [ { "id": "src/a.cs", "label": "a.cs" } ] },
                { "id": "docs", "label": "docs", "hasChildren": true } ] }
            """);

        var tree = Assert.IsType<ListNode>(node);
        Assert.True(tree.IsTree);
        Assert.Equal(3, tree.Total);
        Assert.True(tree.Rows[0].HasChildren);
        Assert.True(tree.Rows[0].Expanded);
        Assert.Equal("a.cs", tree.Rows[0].Children[0].Label);
        Assert.True(tree.Rows[1].HasChildren); // asked for with "expand"
        Assert.Empty(tree.Rows[1].Children);
    }

    [Fact]
    public void Rows_over_the_limit_are_cut_but_counted()
    {
        var items = string.Join(",", Enumerable.Range(0, ViewParser.MaxRows + 10).Select(i => $$"""{ "id": "{{i}}", "label": "r{{i}}" }"""));

        var list = Assert.IsType<ListNode>(Parse($$"""{ "type": "list", "id": "l", "items": [ {{items}} ] }"""));

        Assert.Equal(ViewParser.MaxRows, list.Rows.Count);
        Assert.Equal(ViewParser.MaxRows + 10, list.Total);
    }

    [Theory]
    [InlineData("""{ "type": "chart" }""", "Неизвестный элемент «chart»")]
    [InlineData("""{ "text": "без типа" }""", "Элемент без type")]
    public void Nonsense_becomes_an_error_text(string json, string message)
    {
        var text = Assert.IsType<TextNode>(Parse(json));
        Assert.Equal(TextStyles.Error, text.Style);
        Assert.Equal(message, text.Text);
    }

    [Fact]
    public void Strings_and_arrays_are_shortcuts_and_too_deep_is_an_error()
    {
        Assert.Equal(new TextNode("привет"), Parse("\"привет\""));
        Assert.IsType<StackNode>(Parse("""[ "a", "b" ]"""));

        var deep = string.Concat(Enumerable.Repeat("[", ViewParser.MaxDepth + 5)) + string.Concat(Enumerable.Repeat("]", ViewParser.MaxDepth + 5));
        var error = Assert.IsType<TextNode>(Parse(deep));
        Assert.Contains("вложенность", error.Text);
    }
}
