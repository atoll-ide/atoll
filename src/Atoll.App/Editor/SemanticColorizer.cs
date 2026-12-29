using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Atoll.Core.Settings;

namespace Atoll.App.Editor;

/// <summary>How a kind of name is drawn; null leaves what the grammar gave.</summary>
public readonly record struct SemanticStyle(IBrush? Foreground, bool? Bold, bool? Italic);

/// <summary>
/// Colors over the grammar's ones from what the language server says: the kinds of names, faded code that does
/// nothing, crossed out names that are out of use. Works after TextMate, on the lines being drawn only.
/// </summary>
public sealed class SemanticColorizer : DocumentColorizingTransformer
{
    private const double FadedOpacity = 0.55;

    private readonly TextView _view;
    private readonly Func<SemanticKind, string?, SemanticStyle> _styleOf;
    private readonly Dictionary<SemanticKind, SemanticStyle> _styles = new();
    private readonly Dictionary<Color, IBrush> _faded = new();
    private EditorDocument? _document;
    private bool _names;
    private bool _marked;

    public SemanticColorizer(TextView view, Func<SemanticKind, string?, SemanticStyle> styleOf)
    {
        _view = view;
        _styleOf = styleOf;
        view.LineTransformers.Add(this);
    }

    /// <param name="names">Whether names get their colors; what is unnecessary or deprecated is always shown.</param>
    public void Show(EditorDocument? document, bool names)
    {
        if (ReferenceEquals(document, _document) && names == _names)
        {
            return;
        }

        if (_document is { } old)
        {
            old.SemanticTokensChanged -= OnTokensChanged;
            old.DiagnosticsChanged -= OnDiagnosticsChanged;
        }

        if (document?.LanguageId != _document?.LanguageId)
        {
            _styles.Clear(); // a theme may have rules for one language
        }

        _document = document;
        _names = names;
        if (document is not null)
        {
            document.SemanticTokensChanged += OnTokensChanged;
            document.DiagnosticsChanged += OnDiagnosticsChanged;
        }

        _marked = HasMarks();
        _view.Redraw();
    }

    /// <summary>The theme or its colors changed.</summary>
    public void ForgetStyles() => _styles.Clear();

    /// <summary>Another transformer was added: this one stays the last.</summary>
    public void ToTheEnd()
    {
        _view.LineTransformers.Remove(this);
        _view.LineTransformers.Add(this);
    }

    private void OnTokensChanged()
    {
        if (_names)
        {
            _view.Redraw();
        }
    }

    private void OnDiagnosticsChanged()
    {
        var had = _marked;
        _marked = HasMarks();
        if (had || _marked)
        {
            _view.Redraw();
        }
    }

    private bool HasMarks() => _document?.Diagnostics.Any(d => d.IsUnnecessary || d.IsDeprecated) == true;

    protected override void ColorizeLine(DocumentLine line)
    {
        // Longer lines are drawn in part, see LongLineTransformer.
        if (_document is not { } document || line.Length is 0 or > LongLineTransformer.MaxShown)
        {
            return;
        }

        if (_names)
        {
            var tokens = document.SemanticTokens;
            for (var i = tokens.IndexFrom(line.Offset); i < tokens.Count && tokens[i].Start < line.EndOffset; i++)
            {
                var (start, length, kind) = tokens[i];
                if (!_styles.TryGetValue(kind, out var style))
                {
                    _styles[kind] = style = _styleOf(kind, document.LanguageId);
                }

                if (style != default)
                {
                    ChangeLinePart(Math.Max(start, line.Offset), Math.Min(start + length, line.EndOffset), e => Apply(e, style));
                }
            }
        }

        if (!_marked)
        {
            return;
        }

        foreach (var mark in document.Diagnostics.FindOverlappingSegments(line.Offset, line.Length))
        {
            var start = Math.Max(mark.StartOffset, line.Offset);
            var end = Math.Min(mark.EndOffset, line.EndOffset);
            if (start < end && (mark.IsUnnecessary || mark.IsDeprecated))
            {
                ChangeLinePart(start, end, e =>
                {
                    if (mark.IsUnnecessary && e.TextRunProperties.ForegroundBrush is ISolidColorBrush brush)
                    {
                        e.TextRunProperties.SetForegroundBrush(Faded(brush.Color));
                    }

                    if (mark.IsDeprecated)
                    {
                        e.TextRunProperties.SetTextDecorations(TextDecorations.Strikethrough);
                    }
                });
            }
        }
    }

    private static void Apply(VisualLineElement element, SemanticStyle style)
    {
        if (style.Foreground is { } brush)
        {
            element.TextRunProperties.SetForegroundBrush(brush);
        }

        if (style.Bold is not null || style.Italic is not null)
        {
            var face = element.TextRunProperties.Typeface;
            element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily, style.Italic == true ? FontStyle.Italic : FontStyle.Normal,
                style.Bold == true ? FontWeight.Bold : FontWeight.Normal, face.Stretch));
        }
    }

    private IBrush Faded(Color color)
    {
        if (!_faded.TryGetValue(color, out var brush))
        {
            _faded[color] = brush = new ImmutableSolidColorBrush(color, FadedOpacity);
        }

        return brush;
    }
}
