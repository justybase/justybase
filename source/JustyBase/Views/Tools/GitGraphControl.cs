using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using JustyBase.Core.Git;

namespace JustyBase.Views.Tools;

/// <summary>
/// Renders one commit's branch-graph lane geometry (see <see cref="GitGraphLayout"/>):
/// passing lanes run straight through, collapsing lanes curve into the node, and
/// outgoing edges curve towards their parent lanes. Merge commits get a ringed node.
/// </summary>
public sealed class GitGraphControl : Control
{
    public static readonly StyledProperty<GitGraphRow?> GraphRowProperty =
        AvaloniaProperty.Register<GitGraphControl, GitGraphRow?>(nameof(GraphRow));

    public static readonly StyledProperty<double> LaneWidthProperty =
        AvaloniaProperty.Register<GitGraphControl, double>(nameof(LaneWidth), defaultValue: 14);

    private const double NodeRadius = 4.5;
    private const double MergeRingRadius = 7;

    private static readonly IBrush[] LaneBrushes =
    [
        new SolidColorBrush(Color.Parse("#3FA7D6")),
        new SolidColorBrush(Color.Parse("#E8A33D")),
        new SolidColorBrush(Color.Parse("#6DBE73")),
        new SolidColorBrush(Color.Parse("#E26D5A")),
        new SolidColorBrush(Color.Parse("#9B7EDE")),
        new SolidColorBrush(Color.Parse("#4DB6AC")),
    ];

    private static readonly IPen[] LanePens = LaneBrushes
        .Select(static brush => new Pen(brush, 2))
        .ToArray();

    static GitGraphControl()
    {
        AffectsRender<GitGraphControl>(GraphRowProperty, LaneWidthProperty);
    }

    public GitGraphRow? GraphRow
    {
        get => GetValue(GraphRowProperty);
        set => SetValue(GraphRowProperty, value);
    }

    public double LaneWidth
    {
        get => GetValue(LaneWidthProperty);
        set => SetValue(LaneWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int lanes = Math.Max(1, GraphRow?.LaneCount ?? 1);

        // Tree/list item hosts measure with an infinite height; returning that would make
        // the layout engine throw "Invalid size returned for Measure". The commit row's
        // height comes from its text, and this control stretches to the row at arrange.
        double height = double.IsFinite(availableSize.Height) ? Math.Max(0, availableSize.Height) : 0;
        return new Size(lanes * LaneWidth, height);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        GitGraphRow? row = GraphRow;
        if (row is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        double midY = Bounds.Height / 2;

        foreach (int lane in row.PassingLanes)
        {
            double x = CenterX(lane);
            context.DrawLine(PenFor(lane), new Point(x, 0), new Point(x, Bounds.Height));
        }

        foreach (GitGraphEdge edge in row.IncomingEdges)
        {
            DrawCurve(context, edge.FromLane, top: true, midY, edge.ToLane, row.Lane);
        }

        // Node entry stub from the top edge (tips included, like git log --graph).
        double nodeX = CenterX(row.Lane);
        context.DrawLine(PenFor(row.Lane), new Point(nodeX, 0), new Point(nodeX, midY));

        foreach (GitGraphEdge edge in row.OutgoingEdges)
        {
            DrawCurve(context, edge.FromLane, top: false, midY, edge.ToLane, row.Lane);
        }

        if (row.IsMerge)
        {
            context.DrawEllipse(
                null,
                PenFor(row.Lane),
                new Point(nodeX, midY),
                MergeRingRadius,
                MergeRingRadius);
        }

        context.DrawEllipse(BrushFor(row.Lane), null, new Point(nodeX, midY), NodeRadius, NodeRadius);
    }

    private void DrawCurve(DrawingContext context, int fromLane, bool top, double midY, int toLane, int nodeLane)
    {
        double fromX = CenterX(fromLane);
        double toX = CenterX(toLane);
        IPen pen = PenFor(fromLane);

        if (fromX == toX)
        {
            // Straight segment along one lane.
            Point start = top ? new Point(fromX, 0) : new Point(fromX, midY);
            Point end = top ? new Point(fromX, midY) : new Point(fromX, Bounds.Height);
            context.DrawLine(pen, start, end);
            return;
        }

        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            if (top)
            {
                ctx.BeginFigure(new Point(fromX, 0), isFilled: false);
                ctx.QuadraticBezierTo(new Point(fromX, midY), new Point(toX, midY));
            }
            else
            {
                ctx.BeginFigure(new Point(fromX, midY), isFilled: false);
                ctx.QuadraticBezierTo(new Point(toX, midY), new Point(toX, Bounds.Height));
            }
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private double CenterX(int lane) => lane * LaneWidth + (LaneWidth / 2);

    private static IBrush BrushFor(int lane) => LaneBrushes[Math.Abs(lane) % LaneBrushes.Length];

    private static IPen PenFor(int lane) => LanePens[Math.Abs(lane) % LanePens.Length];
}
