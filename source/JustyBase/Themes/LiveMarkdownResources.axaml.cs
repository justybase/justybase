#if AI
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace JustyBase.Themes;

/// <summary>LiveMarkdown defaults, precompiled so trimming and Native AOT keep them.</summary>
public partial class LiveMarkdownResources : ResourceDictionary
{
    public LiveMarkdownResources()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
#endif
