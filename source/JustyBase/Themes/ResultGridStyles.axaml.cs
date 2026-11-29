using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace JustyBase.Themes;

/// <summary>Result-grid styles, precompiled so <c>StyleInclude</c> can load them at runtime.</summary>
public partial class ResultGridStyles : Styles
{
    public ResultGridStyles()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
