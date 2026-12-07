using Avalonia.Controls;
using Atoll.Sdk.UI;
using Atoll.Core.Editing;

namespace Atoll.App.Editor;

/// <summary>
/// The island next to the completion list: the selected item's type or signature (colored as code
/// of the file's language) and its documentation. Hidden when the item has neither.
/// </summary>
public sealed class CompletionDocsView
{
    private readonly Border _border;
    private readonly StackPanel _content;

    public CompletionDocsView(Border border, StackPanel content)
    {
        _border = border;
        _content = content;
    }

    public void Show(CodeCompletionItem? item, string? languageId)
    {
        var detail = item?.FullDetail ?? item?.Detail;
        var documentation = item?.Documentation;
        // Words and snippet names have only a hint ("слово", "из config.json"): nothing to explain.
        var hasDetail = !string.IsNullOrWhiteSpace(detail) && item!.IsSmart;
        if (!hasDetail && string.IsNullOrWhiteSpace(documentation))
        {
            Hide();
            return;
        }

        var markdown = (hasDetail ? $"```{languageId}\n{detail}\n```\n\n" : "") + (documentation ?? "");
        _content.Children.Clear();
        MarkdownView.AddBlocks(_content, HoverMarkdown.Parse(markdown), _border, languageId);
        _border.IsVisible = true;
    }

    public void Hide()
    {
        _border.IsVisible = false;
        _content.Children.Clear();
    }
}
