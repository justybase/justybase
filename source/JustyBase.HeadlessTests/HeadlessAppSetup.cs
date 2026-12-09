using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using JustyBase.Converters;

namespace JustyBase.HeadlessTests;

internal sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml"))
        {
            Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml")
        });
        Styles.Add(new StyleInclude(new Uri("avares://TreeDataGrid.Avalonia/Themes/Fluent.axaml"))
        {
            Source = new Uri("avares://TreeDataGrid.Avalonia/Themes/Fluent.axaml")
        });
        Styles.Add(new StyleInclude(new Uri("avares://JustyBase/Themes/ResultGridStyles.axaml"))
        {
            Source = new Uri("avares://JustyBase/Themes/ResultGridStyles.axaml")
        });
        Styles.Add(new StyleInclude(new Uri("avares://LiveMarkdown.Avalonia/Styles.axaml"))
        {
            Source = new Uri("avares://LiveMarkdown.Avalonia/Styles.axaml")
        });
        Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://LiveMarkdown.Avalonia/Defaults.axaml"))
        {
            Source = new Uri("avares://LiveMarkdown.Avalonia/Defaults.axaml")
        });

        // Product views pull a few resources from App.axaml (icons and converters); provide
        // them so real tool/document views can be hosted by these tests.
        Resources["CloseX"] = new StreamGeometry();
        Resources["FilterIcon"] = new StreamGeometry();
        Resources["databaseIconConverter"] = new DatabaseIconConverter();
        Resources["ResultGridActiveTabBrush"] = new SolidColorBrush(Color.Parse("#DCEBFA"));
    }
}

internal static class HeadlessAppSetup
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });
}
