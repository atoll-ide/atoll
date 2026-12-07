using System;
using Avalonia.Markup.Xaml;
using Atoll.Core.Localization;

namespace Atoll.App.Common;

/// <summary>
/// A UI text in the chosen language, for .axaml: <c>Text="{l:T 'files.open', 'Open'}"</c> with
/// <c>xmlns:l="using:Atoll.App.Common"</c>. Same key and English text as <see cref="L.T(string, string)"/>
/// in code. The language is fixed at startup, so the text is taken once, when the control is built.
/// </summary>
public sealed class TExtension : MarkupExtension
{
    public TExtension()
    {
    }

    public TExtension(string key, string text)
    {
        Key = key;
        Text = text;
    }

    public string Key { get; set; } = "";

    /// <summary>The English text.</summary>
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Key, Text);
}
