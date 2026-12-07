using Avalonia.Media;
using Avalonia.Media.Immutable;
using Atoll.Core.Editing;

namespace Atoll.App.Editor;

/// <summary>A line of the editor's completion list: a small colored kind badge, the label and a hint.</summary>
public sealed class CodeCompletionRow
{
    private static readonly IBrush FunctionBrush = Brush("#B180D7");
    private static readonly IBrush VariableBrush = Brush("#75BEFF");
    private static readonly IBrush TypeBrush = Brush("#EE9D28");
    private static readonly IBrush KeywordBrush = Brush("#8F9BB3");
    private static readonly IBrush SnippetBrush = Brush("#73C991");
    private static readonly IBrush TextBrush = Brush("#8A8F98");

    public CodeCompletionRow(CodeCompletionItem item)
    {
        _item = item;
        Original = item;
        (Badge, BadgeBrush) = item.Kind switch
        {
            CodeCompletionKind.Method or CodeCompletionKind.Function => ("ƒ", FunctionBrush),
            CodeCompletionKind.Variable => ("v", VariableBrush),
            CodeCompletionKind.Field => ("f", VariableBrush),
            CodeCompletionKind.Property => ("p", VariableBrush),
            CodeCompletionKind.Constant => ("c", VariableBrush),
            CodeCompletionKind.Class => ("C", TypeBrush),
            CodeCompletionKind.Interface => ("I", TypeBrush),
            CodeCompletionKind.Enum => ("E", TypeBrush),
            CodeCompletionKind.Module => ("M", TypeBrush),
            CodeCompletionKind.Keyword => ("k", KeywordBrush),
            CodeCompletionKind.Snippet => ("{}", SnippetBrush),
            CodeCompletionKind.File => ("F", TextBrush),
            CodeCompletionKind.Reference => ("#", VariableBrush),
            _ => ("ab", TextBrush),
        };
    }

    private CodeCompletionItem _item;

    /// <summary>The item; replaced by its resolved version (with type and documentation) when that arrives.</summary>
    public CodeCompletionItem Item
    {
        get => _item;
        set => _item = value;
    }

    /// <summary>The item as it came in the list (the key for resolving it).</summary>
    public CodeCompletionItem Original { get; }

    public bool IsResolved { get; set; }

    public string Label => Item.Label;

    /// <summary>
    /// The hint as it came in the list. What resolving adds is shown in the details island only, so
    /// rows do not change as the selection moves over them (as in VS Code).
    /// </summary>
    public string Detail => Original.Detail ?? "";
    public string Badge { get; }
    public IBrush BadgeBrush { get; }

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
