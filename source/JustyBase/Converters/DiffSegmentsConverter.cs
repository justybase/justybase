using Avalonia.Controls.Documents;
using Avalonia.Data.Converters;
using Avalonia.Media;
using JustyBase.ViewModels;
using System.Globalization;

namespace JustyBase.Converters;

/// <summary>
/// Turns word-level diff segments into inline runs, highlighting changed words
/// more strongly than the whole-line background behind them.
/// </summary>
public sealed class DiffSegmentsConverter : IValueConverter
{
    private static readonly IBrush InsertedBrush = new SolidColorBrush(Color.Parse("#4D2E9E4F"));
    private static readonly IBrush DeletedBrush = new SolidColorBrush(Color.Parse("#4DE5484D"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var inlines = new InlineCollection();
        if (value is not IReadOnlyList<DiffSegment> segments)
        {
            return inlines;
        }

        foreach (DiffSegment segment in segments)
        {
            var run = new Run(segment.Text)
            {
                Background = segment.Type switch
                {
                    "Inserted" => InsertedBrush,
                    "Deleted" => DeletedBrush,
                    _ => null,
                },
            };
            inlines.Add(run);
        }

        return inlines;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
