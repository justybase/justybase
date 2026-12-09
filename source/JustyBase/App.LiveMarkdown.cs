#if AI
namespace JustyBase;

public partial class App
{
    // The resources themselves are precompiled XAML classes: dynamic ResourceInclude /
    // StyleInclude calls are not safe under trimming and crash the Native AOT build.
    private void LoadLiveMarkdownResources()
    {
        Resources.MergedDictionaries.Add(new Themes.LiveMarkdownResources());
        Styles.Add(new Themes.LiveMarkdownStyles());
    }
}
#endif
