using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace JustyBase.Controls;

/// <summary>
/// TextBlock that emphasizes every occurrence of a query inside its text. Schema search uses it
/// for object names and parent objects so a match is visible without reading the whole row.
/// Matching runs are bold and use the accent brush, which stays readable in both themes.
/// </summary>
public sealed class HighlightTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> FullTextProperty =
        AvaloniaProperty.Register<HighlightTextBlock, string?>(nameof(FullText));

    public static readonly StyledProperty<string?> HighlightProperty =
        AvaloniaProperty.Register<HighlightTextBlock, string?>(nameof(Highlight));

    private IBrush? _accentBrush;

    static HighlightTextBlock()
    {
        FullTextProperty.Changed.AddClassHandler<HighlightTextBlock>((block, _) => block.RebuildInlines());
        HighlightProperty.Changed.AddClassHandler<HighlightTextBlock>((block, _) => block.RebuildInlines());
    }

    public string? FullText
    {
        get => GetValue(FullTextProperty);
        set => SetValue(FullTextProperty, value);
    }

    public string? Highlight
    {
        get => GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _accentBrush = this.TryFindResource("SystemAccentColorBrush", out object? resource)
            ? resource as IBrush
            : null;
        RebuildInlines();
    }

    private void RebuildInlines()
    {
        // The collection is created lazily by TextBlock; reuse it from then on.
        Inlines = Inlines is { } current ? current : new InlineCollection();
        Inlines.Clear();

        string text = FullText ?? string.Empty;
        string query = Highlight?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        if (query.Length == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        int index = 0;
        while (index < text.Length)
        {
            int match = text.IndexOf(query, index, StringComparison.OrdinalIgnoreCase);
            if (match < 0)
            {
                Inlines.Add(new Run(text[index..]));
                break;
            }

            if (match > index)
            {
                Inlines.Add(new Run(text[index..match]));
            }

            Inlines.Add(new Run(text.Substring(match, query.Length))
            {
                FontWeight = FontWeight.Bold,
                Foreground = _accentBrush,
            });

            index = match + query.Length;
        }
    }
}
