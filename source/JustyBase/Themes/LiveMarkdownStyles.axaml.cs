#if AI
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace JustyBase.Themes;

/// <summary>JustyBase's LiveMarkdown styles, precompiled for trim/AOT-safe loading.</summary>
public partial class LiveMarkdownStyles : Styles
{
    public LiveMarkdownStyles()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
#endif
