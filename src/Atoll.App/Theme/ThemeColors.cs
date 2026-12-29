using System.Collections.Generic;
using Atoll.Core.Localization;
using Avalonia.Media;
using Atoll.Core.Settings;

namespace Atoll.App.Theme;

/// <summary>
/// The colors the user actually sets. Everything else (window background,
/// borders, muted text, selection) is derived from these in <see cref="ThemeEngine"/>.
/// Syntax colors are independent: each one is set directly.
/// </summary>
public sealed class ThemeColors
{
    public string Name { get; set; } = "";

    // Base colors
    public Color Background { get; set; }
    public Color Text { get; set; }
    public Color Accent { get; set; }

    // Syntax colors
    public Color KeywordColor { get; set; }
    public Color StringColor { get; set; }
    public Color CommentColor { get; set; }
    public Color FunctionColor { get; set; }
    public Color TypeColor { get; set; }
    public Color NumberColor { get; set; }

    // Null: the group looks as before these colors existed (variables, properties and parameters like
    // text, tags like keywords, attributes like types), and follows those colors when they change.
    public Color? VariableColor { get; set; }
    public Color? PropertyColor { get; set; }
    public Color? ParameterColor { get; set; }
    public Color? TagColor { get; set; }
    public Color? AttributeColor { get; set; }

    /// <summary>
    /// All token rules of an imported VS Code theme, or null for our own themes. Never changed in place
    /// (a new list on every change), so clones may share it.
    /// </summary>
    public IReadOnlyList<TokenRule>? TokenColors { get; set; }

    /// <summary>The <c>semanticTokenColors</c> of an imported theme, or null; like <see cref="TokenColors"/> never changed in place.</summary>
    public IReadOnlyList<TokenRule>? SemanticColors { get; set; }

    /// <summary>False: the imported theme does not want the names colored by the language server.</summary>
    public bool? SemanticHighlighting { get; set; }

    /// <summary>The color a group of code has now.</summary>
    public Color Syntax(SyntaxGroup group) => group switch
    {
        SyntaxGroup.Keyword => KeywordColor,
        SyntaxGroup.String => StringColor,
        SyntaxGroup.Comment => CommentColor,
        SyntaxGroup.Function => FunctionColor,
        SyntaxGroup.Type => TypeColor,
        SyntaxGroup.Number => NumberColor,
        SyntaxGroup.Variable => VariableColor ?? Text,
        SyntaxGroup.Property => PropertyColor ?? Text,
        SyntaxGroup.Parameter => ParameterColor ?? Text,
        SyntaxGroup.Tag => TagColor ?? KeywordColor,
        SyntaxGroup.Attribute => AttributeColor ?? TypeColor,
        _ => Text,
    };

    /// <summary>Sets a group's color; in an imported theme every rule of the group gets it.</summary>
    public void SetSyntax(SyntaxGroup group, Color color)
    {
        switch (group)
        {
            case SyntaxGroup.Keyword: KeywordColor = color; break;
            case SyntaxGroup.String: StringColor = color; break;
            case SyntaxGroup.Comment: CommentColor = color; break;
            case SyntaxGroup.Function: FunctionColor = color; break;
            case SyntaxGroup.Type: TypeColor = color; break;
            case SyntaxGroup.Number: NumberColor = color; break;
            case SyntaxGroup.Variable: VariableColor = color; break;
            case SyntaxGroup.Property: PropertyColor = color; break;
            case SyntaxGroup.Parameter: ParameterColor = color; break;
            case SyntaxGroup.Tag: TagColor = color; break;
            case SyntaxGroup.Attribute: AttributeColor = color; break;
        }

        if (TokenColors is { } rules)
        {
            TokenColors = TokenRules.Recolor(rules, group, ColorHex.ToHex(color));
        }

        if (SemanticColors is { } semantic)
        {
            SemanticColors = SemanticRules.Recolor(semantic, group, ColorHex.ToHex(color));
        }
    }

    /// <summary>A short text that changes whenever anything the code coloring uses changes.</summary>
    public string SyntaxKey()
    {
        var key = new System.Text.StringBuilder();
        key.Append(Text).Append(',').Append(Background);
        foreach (var group in SyntaxGroups.All)
        {
            key.Append(',').Append(Syntax(group));
        }

        // The rules list is replaced on every change, so its identity is enough.
        key.Append(',').Append(TokenColors is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(TokenColors));
        key.Append(',').Append(SemanticColors is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(SemanticColors));
        key.Append(',').Append(SemanticHighlighting);
        return key.ToString();
    }

    // Shape
    public double Radius { get; set; } = 6;
    public double Gap { get; set; } = 6;

    /// <summary>Sizes of the interface: <see cref="Atoll.Core.Settings.UiDensity"/> (-1, 0, 1).</summary>
    public int Density { get; set; }

    public ThemeColors Clone() => (ThemeColors)MemberwiseClone();
}

public static class ThemePresets
{
    public static readonly ThemeColors Dark = new()
    {
        Name = L.T("theme.dark", "Dark"),
        Background = Color.Parse("#1F2028"),
        Text = Color.Parse("#DADCE5"),
        Accent = Color.Parse("#7B93FF"),
        KeywordColor = Color.Parse("#C792EA"),
        StringColor = Color.Parse("#A5D6A7"),
        CommentColor = Color.Parse("#6B7089"),
        FunctionColor = Color.Parse("#82AAFF"),
        TypeColor = Color.Parse("#FFCB6B"),
        NumberColor = Color.Parse("#F78C6C"),
    };

    public static readonly ThemeColors Light = new()
    {
        Name = L.T("theme.light", "Light"),
        Background = Color.Parse("#FBFBFC"),
        Text = Color.Parse("#1F2328"),
        Accent = Color.Parse("#3D6FE0"),
        KeywordColor = Color.Parse("#8250DF"),
        StringColor = Color.Parse("#0A7A3E"),
        CommentColor = Color.Parse("#8C959F"),
        FunctionColor = Color.Parse("#3D6FE0"),
        TypeColor = Color.Parse("#B35900"),
        NumberColor = Color.Parse("#CF222E"),
    };

    /// <summary>Built-in themes: always there, cannot be deleted. The user's own ones are in <see cref="ThemeStore.Library"/>.</summary>
    public static IReadOnlyList<ThemeColors> All { get; } = new[] { Dark, Light };
}
