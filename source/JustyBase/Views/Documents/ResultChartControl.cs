using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustyBase.Services.Charts;

namespace JustyBase.Views.Documents;

/// <summary>
/// Owner-drawn result chart: line/bar/scatter/pie over a
/// <see cref="ResultChartModel"/> snapshot. Data is never interactive — the
/// control only renders axes, gridlines, series and legend.
/// </summary>
public sealed class ResultChartControl : Control
{
    public static readonly StyledProperty<ResultChartModel?> ModelProperty =
        AvaloniaProperty.Register<ResultChartControl, ResultChartModel?>(nameof(Model));

    private static readonly IBrush[] Palette =
    [
        new SolidColorBrush(Color.Parse("#2563EB")),
        new SolidColorBrush(Color.Parse("#DC2626")),
        new SolidColorBrush(Color.Parse("#059669")),
        new SolidColorBrush(Color.Parse("#D97706")),
        new SolidColorBrush(Color.Parse("#7C3AED")),
        new SolidColorBrush(Color.Parse("#0891B2")),
        new SolidColorBrush(Color.Parse("#DB2777")),
        new SolidColorBrush(Color.Parse("#65A30D")),
    ];

    private static readonly Typeface TextTypeface = new(FontFamily.Default);
    private static readonly Typeface BoldTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    static ResultChartControl()
    {
        AffectsRender<ResultChartControl>(ModelProperty);
    }

    public ResultChartModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IBrush background = ResolveBrush("SystemControlBackgroundAltHighBrush", Color.Parse("#FFFFFF"));
        context.FillRectangle(background, new Rect(Bounds.Size));

        ResultChartModel? model = Model;
        if (model is null || model.Series.Count == 0 || Bounds.Width <= 40 || Bounds.Height <= 40)
        {
            return;
        }

        if (model.Kind == ResultChartKind.Pie)
        {
            DrawPie(context, model);
            return;
        }

        DrawCartesian(context, model);
    }

    private void DrawCartesian(DrawingContext context, ResultChartModel model)
    {
        const double marginLeft = 60;
        const double marginRight = 14;
        const double marginBottom = 36;
        double marginTop = 18 + (model.Series.Count * 17);

        var plot = new Rect(
            marginLeft,
            marginTop,
            Math.Max(10, Bounds.Width - marginLeft - marginRight),
            Math.Max(10, Bounds.Height - marginTop - marginBottom));

        double min = double.MaxValue;
        double max = double.MinValue;
        foreach (ResultChartSeries series in model.Series)
        {
            foreach (double? value in series.Values)
            {
                if (value is { } v)
                {
                    min = Math.Min(min, v);
                    max = Math.Max(max, v);
                }
            }
        }

        if (min == double.MaxValue)
        {
            DrawText(context, "No numeric values.", TextTypeface, 12, MutedBrush(), new Point(plot.Left + 8, plot.Top + 8));
            return;
        }

        if (model.Kind == ResultChartKind.Bar)
        {
            min = Math.Min(0, min);
            max = Math.Max(0, max);
        }

        if (max == min)
        {
            max += 1;
            min -= 1;
        }

        double pad = (max - min) * 0.06;
        min -= pad;
        max += pad;

        IBrush textBrush = ResolveBrush("SystemControlForegroundBaseHighBrush", Color.Parse("#1B1B1B"));
        IBrush axisBrush = ResolveBrush("SystemControlForegroundBaseMediumBrush", Color.Parse("#8A8A8A"));
        var gridPen = new Pen(new SolidColorBrush(Color.Parse("#80808080")), 1);
        var axisPen = new Pen(axisBrush, 1);

        double Y(double value) => plot.Bottom - ((value - min) / (max - min) * plot.Height);

        // Horizontal gridlines with value labels.
        for (int i = 0; i <= 4; i++)
        {
            double value = min + ((max - min) * i / 4);
            double y = Y(value);
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(context, FormatNumber(value), TextTypeface, 11, textBrush,
                new Point(4, y - 6), alignRightInto: plot.Left - 6);
        }

        // Category labels (thinned to about ten).
        int categoryCount = Math.Max(1, model.Categories.Count);
        int labelStep = Math.Max(1, (int)Math.Ceiling(categoryCount / 10.0));
        for (int i = 0; i < categoryCount; i += labelStep)
        {
            if (i % labelStep != 0 || i >= model.Categories.Count)
            {
                continue;
            }

            double x = plot.Left + ((i + 0.5) * plot.Width / categoryCount);
            var label = new FormattedText(
                Truncate(model.Categories[i], 14), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, TextTypeface, 11, textBrush);
            context.DrawText(label, new Point(x - (label.Width / 2), plot.Bottom + 8));
        }

        // Axes.
        context.DrawLine(axisPen, new Point(plot.Left, plot.Top), new Point(plot.Left, plot.Bottom));
        context.DrawLine(axisPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));

        for (int s = 0; s < model.Series.Count; s++)
        {
            ResultChartSeries series = model.Series[s];
            IBrush brush = Palette[s % Palette.Length];
            switch (model.Kind)
            {
                case ResultChartKind.Line:
                    DrawLineSeries(context, plot, series, brush, Y);
                    break;
                case ResultChartKind.Bar:
                    DrawBarSeries(context, plot, series, brush, s, model.Series.Count, Y, min);
                    break;
                case ResultChartKind.Scatter:
                    DrawScatterSeries(context, plot, series, brush, Y);
                    break;
                case ResultChartKind.Pie:
                    break;
            }
        }

        DrawLegend(context, model, new Point(plot.Left, 4));
    }

    private static void DrawLineSeries(
        DrawingContext context,
        Rect plot,
        ResultChartSeries series,
        IBrush brush,
        Func<double, double> yOf)
    {
        int count = series.Values.Count;
        if (count == 0)
        {
            return;
        }

        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            bool penDown = false;
            for (int i = 0; i < count; i++)
            {
                if (series.Values[i] is not { } value)
                {
                    penDown = false;
                    continue;
                }

                double x = count == 1 ? plot.Left + (plot.Width / 2) : plot.Left + (i * plot.Width / (count - 1));
                var point = new Point(x, yOf(value));
                if (!penDown)
                {
                    ctx.BeginFigure(point, isFilled: false);
                    penDown = true;
                }
                else
                {
                    ctx.LineTo(point);
                }
            }
        }

        context.DrawGeometry(null, new Pen(brush, 2), geometry);
    }

    private static void DrawBarSeries(
        DrawingContext context,
        Rect plot,
        ResultChartSeries series,
        IBrush brush,
        int seriesIndex,
        int seriesCount,
        Func<double, double> yOf,
        double min)
    {
        int count = Math.Max(1, series.Values.Count);
        double groupWidth = plot.Width / count;
        double slotWidth = groupWidth / Math.Max(1, seriesCount);
        double barWidth = Math.Max(1, slotWidth * 0.72);
        double baselineY = yOf(Math.Max(0, min));

        for (int i = 0; i < series.Values.Count; i++)
        {
            if (series.Values[i] is not { } value)
            {
                continue;
            }

            double x = plot.Left + (i * groupWidth) + (seriesIndex * slotWidth) + ((slotWidth - barWidth) / 2);
            double y = yOf(value);
            var rect = new Rect(x, Math.Min(y, baselineY), barWidth, Math.Max(1, Math.Abs(baselineY - y)));
            context.FillRectangle(brush, rect);
        }
    }

    private static void DrawScatterSeries(
        DrawingContext context,
        Rect plot,
        ResultChartSeries series,
        IBrush brush,
        Func<double, double> yOf)
    {
        int count = series.Values.Count;
        for (int i = 0; i < count; i++)
        {
            if (series.Values[i] is not { } value)
            {
                continue;
            }

            double x = count == 1 ? plot.Left + (plot.Width / 2) : plot.Left + (i * plot.Width / (count - 1));
            var rect = new Rect(x - 3.5, yOf(value) - 3.5, 7, 7);
            context.DrawEllipse(brush, null, rect);
        }
    }

    private void DrawPie(DrawingContext context, ResultChartModel model)
    {
        ResultChartSeries series = model.Series[0];
        double total = series.Values.Sum(static v => Math.Abs(v ?? 0));
        if (total <= 0)
        {
            return;
        }

        double legendWidth = Math.Min(260, Bounds.Width * 0.34);
        double pieAreaWidth = Math.Max(60, Bounds.Width - legendWidth - 24);
        var center = new Point(12 + (pieAreaWidth / 2), Bounds.Height / 2);
        double radius = Math.Min(pieAreaWidth, Bounds.Height) / 2 - 12;
        if (radius <= 4)
        {
            return;
        }

        IBrush textBrush = ResolveBrush("SystemControlForegroundBaseHighBrush", Color.Parse("#1B1B1B"));
        double startAngle = -Math.PI / 2;
        var legendOrigin = new Point(center.X + radius + 20, Math.Max(12, (Bounds.Height / 2) - (series.Values.Count * 9)));

        for (int i = 0; i < series.Values.Count; i++)
        {
            double value = Math.Abs(series.Values[i] ?? 0);
            IBrush brush = Palette[i % Palette.Length];
            string label = i < model.Categories.Count ? model.Categories[i] : i.ToString(CultureInfo.InvariantCulture);
            double percent = value / total * 100;

            if (value > 0)
            {
                double sweep = value / total * Math.PI * 2;
                if (sweep >= Math.PI * 2 - 0.0001)
                {
                    context.DrawEllipse(brush, null, new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));
                }
                else
                {
                    var start = new Point(
                        center.X + (radius * Math.Cos(startAngle)),
                        center.Y + (radius * Math.Sin(startAngle)));
                    double endAngle = startAngle + sweep;
                    var end = new Point(
                        center.X + (radius * Math.Cos(endAngle)),
                        center.Y + (radius * Math.Sin(endAngle)));

                    var geometry = new StreamGeometry();
                    using (StreamGeometryContext ctx = geometry.Open())
                    {
                        ctx.BeginFigure(center, isFilled: true);
                        ctx.LineTo(start);
                        ctx.ArcTo(end, new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise);
                        ctx.LineTo(center);
                    }

                    context.DrawGeometry(brush, null, geometry);
                }

                startAngle += value / total * Math.PI * 2;
            }

            var legendPoint = new Point(legendOrigin.X, legendOrigin.Y + (i * 18));
            context.FillRectangle(brush, new Rect(legendPoint.X, legendPoint.Y + 2, 10, 10));
            DrawText(context, $"{Truncate(label, 28)} ({percent:0.#}%)", TextTypeface, 11, textBrush,
                new Point(legendPoint.X + 16, legendPoint.Y));
        }
    }

    private void DrawLegend(DrawingContext context, ResultChartModel model, Point origin)
    {
        IBrush textBrush = ResolveBrush("SystemControlForegroundBaseHighBrush", Color.Parse("#1B1B1B"));
        double x = origin.X;
        for (int i = 0; i < model.Series.Count; i++)
        {
            IBrush brush = Palette[i % Palette.Length];
            var linePoint = new Point(x, origin.Y + (i * 17));
            context.FillRectangle(brush, new Rect(linePoint.X, linePoint.Y + 2, 12, 10));
            var label = new FormattedText(
                model.Series[i].Name, CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, BoldTypeface, 11, textBrush);
            context.DrawText(label, new Point(linePoint.X + 16, linePoint.Y));
        }
    }

    private void DrawText(
        DrawingContext context,
        string text,
        Typeface typeface,
        double size,
        IBrush brush,
        Point origin,
        double? alignRightInto = null)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush);
        double x = alignRightInto is { } edge ? edge - formatted.Width : origin.X;
        context.DrawText(formatted, new Point(x, origin.Y));
    }

    private IBrush MutedBrush()
        => ResolveBrush("SystemControlForegroundBaseMediumBrush", Color.Parse("#616161"));

    private IBrush ResolveBrush(string resourceKey, Color fallbackColor)
        => this.TryFindResource(resourceKey, out object? value) && value is IBrush brush
            ? brush
            : new SolidColorBrush(fallbackColor);

    private static string FormatNumber(double value)
    {
        double abs = Math.Abs(value);
        return abs >= 10000 || (abs > 0 && abs < 0.01)
            ? value.ToString("0.##E+00", CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..Math.Max(0, maxLength - 1)] + "…";
}
