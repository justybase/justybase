using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using JustyBase.PluginCommon.Models;
using JustyBase.ViewModels.Documents;
using System.Globalization;

namespace JustyBase.Views.Documents;

/// <summary>
/// Schema (ERD) canvas: draws table boxes and FK elbow connectors, supports
/// drag-to-move tables, drag-to-pan the canvas and wheel zoom around the cursor.
/// Positions live on the layout model; the control only renders and edits them.
/// </summary>
public sealed class SchemaDiagramControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<SchemaDiagramTable>?> TablesProperty =
        AvaloniaProperty.Register<SchemaDiagramControl, IReadOnlyList<SchemaDiagramTable>?>(nameof(Tables));

    public static readonly StyledProperty<IReadOnlyList<DatabaseForeignKey>?> ForeignKeysProperty =
        AvaloniaProperty.Register<SchemaDiagramControl, IReadOnlyList<DatabaseForeignKey>?>(nameof(ForeignKeys));

    private const double MinZoom = 0.15;
    private const double MaxZoom = 3.0;
    private const double ArrowLength = 7;
    private const double ArrowSpread = 4;

    private static readonly IBrush EdgeBrush = new SolidColorBrush(Color.Parse("#7A8699"));
    private static readonly Pen EdgePen = new(EdgeBrush, 1.5);
    private static readonly Pen ExternalEdgePen = new(EdgeBrush, 1.5, new DashStyle([4d, 3d], 0));
    private static readonly Typeface NormalTypeface = new(FontFamily.Default);
    private static readonly Typeface BoldTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface MonoTypeface = new("Consolas, Cascadia Mono, monospace", FontStyle.Normal, FontWeight.SemiBold);

    private double _zoom = 1;
    private Point _pan;
    private bool _fitApplied;
    private IReadOnlyList<SchemaDiagramTable>? _fitTables;
    private Dictionary<string, SchemaDiagramTable>? _tablesByName;
    private SchemaDiagramTable? _dragTable;
    private Point _dragOffset;
    private bool _panning;
    private Point _lastPointer;

    /// <summary>Raised when a table drag ends (its position changed on the layout model).</summary>
    public event EventHandler? LayoutChanged;

    static SchemaDiagramControl()
    {
        AffectsRender<SchemaDiagramControl>(TablesProperty, ForeignKeysProperty);
    }

    public IReadOnlyList<SchemaDiagramTable>? Tables
    {
        get => GetValue(TablesProperty);
        set => SetValue(TablesProperty, value);
    }

    public IReadOnlyList<DatabaseForeignKey>? ForeignKeys
    {
        get => GetValue(ForeignKeysProperty);
        set => SetValue(ForeignKeysProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IBrush canvasBrush = ResolveBrush("SystemControlBackgroundAltHighBrush", Color.Parse("#FFFFFF"));
        context.FillRectangle(canvasBrush, new Rect(Bounds.Size));

        IReadOnlyList<SchemaDiagramTable>? tables = Tables;
        if (tables is null || tables.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        EnsureFit(tables);
        _tablesByName ??= BuildTableIndex(tables);

        var transform = Matrix.CreateTranslation(_pan.X, _pan.Y) * Matrix.CreateScale(_zoom, _zoom);
        using (context.PushTransform(transform))
        {
            DrawEdges(context);
            foreach (SchemaDiagramTable table in tables)
            {
                DrawTable(context, table);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Tables is null)
        {
            return;
        }

        _lastPointer = e.GetPosition(this);
        Point world = ScreenToWorld(_lastPointer);
        SchemaDiagramTable? hit = HitTableHeader(world);
        if (hit is not null)
        {
            _dragTable = hit;
            _dragOffset = new Point(world.X - hit.X, world.Y - hit.Y);
        }
        else
        {
            _panning = true;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point current = e.GetPosition(this);

        if (_dragTable is not null)
        {
            Point world = ScreenToWorld(current);
            _dragTable.X = Math.Max(0, world.X - _dragOffset.X);
            _dragTable.Y = Math.Max(0, world.Y - _dragOffset.Y);
            InvalidateVisual();
        }
        else if (_panning)
        {
            _pan += current - _lastPointer;
            InvalidateVisual();
        }

        _lastPointer = current;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        bool moved = _dragTable is not null;
        _dragTable = null;
        _panning = false;
        e.Pointer.Capture(null);
        if (moved)
        {
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Tables is null)
        {
            return;
        }

        Point position = e.GetPosition(this);
        Point worldBefore = ScreenToWorld(position);
        double factor = e.Delta.Y > 0 ? 1.1 : 1 / 1.1;
        _zoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        _pan = new Point(position.X - (worldBefore.X * _zoom), position.Y - (worldBefore.Y * _zoom));
        InvalidateVisual();
        e.Handled = true;
    }

    private void DrawEdges(DrawingContext context)
    {
        if (ForeignKeys is null || _tablesByName is null)
        {
            return;
        }

        foreach (DatabaseForeignKey fk in ForeignKeys)
        {
            string targetKey = SchemaDiagramLayout.ReferenceKey(fk);
            if (!_tablesByName.TryGetValue(fk.Table, out SchemaDiagramTable? from) ||
                (!_tablesByName.TryGetValue(targetKey, out SchemaDiagramTable? to)
                 && !_tablesByName.TryGetValue(fk.ReferencedTable, out to)) ||
                fk.Columns.Count == 0 || fk.ReferencedColumns.Count == 0)
            {
                continue;
            }

            double fromY = RowCenter(from, fk.Columns[0]);
            double toY = RowCenter(to, fk.ReferencedColumns[0]);
            (Point start, Point end, double elbowX) = ComputeEdgeAnchors(from, fromY, to, toY);
            Pen pen = to.IsExternal ? ExternalEdgePen : EdgePen;

            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(start, isFilled: false);
                ctx.LineTo(new Point(elbowX, start.Y));
                ctx.LineTo(new Point(elbowX, end.Y));
                ctx.LineTo(end);
            }

            context.DrawGeometry(null, pen, geometry);

            // Arrowhead at the referenced end, pointing the way the connector travels.
            double direction = Math.Sign(end.X - elbowX);
            if (direction == 0)
            {
                direction = 1;
            }

            var arrow = new StreamGeometry();
            using (StreamGeometryContext ctx = arrow.Open())
            {
                ctx.BeginFigure(end, isFilled: false);
                ctx.LineTo(new Point(end.X - (ArrowLength * direction), end.Y - ArrowSpread));
                ctx.BeginFigure(end, isFilled: false);
                ctx.LineTo(new Point(end.X - (ArrowLength * direction), end.Y + ArrowSpread));
            }

            context.DrawGeometry(null, pen, arrow);
        }
    }

    /// <summary>
    /// Computes the connector path for one foreign key. The layout places referenced
    /// tables left of the referencing ones, so the child is anchored on its left edge
    /// and the parent on its right edge; the elbow sits in the gap between the boxes.
    /// When a table was dragged across (parent on the right) the anchors flip.
    /// </summary>
    public static (Point Start, Point End, double ElbowX) ComputeEdgeAnchors(
        SchemaDiagramTable child,
        double childY,
        SchemaDiagramTable parent,
        double parentY)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(parent);

        bool parentIsLeft = parent.X + parent.Width <= child.X;
        Point start = parentIsLeft
            ? new Point(child.X, childY)
            : new Point(child.X + child.Width, childY);
        Point end = parentIsLeft
            ? new Point(parent.X + parent.Width, parentY)
            : new Point(parent.X, parentY);
        return (start, end, (start.X + end.X) / 2);
    }

    private static double RowCenter(SchemaDiagramTable table, string column) =>
        table.Y + SchemaDiagramLayout.HeaderHeight
        + (RowOf(table, column) * SchemaDiagramLayout.RowHeight)
        + (SchemaDiagramLayout.RowHeight / 2);

    private void DrawTable(DrawingContext context, SchemaDiagramTable table)
    {
        var rect = new Rect(table.X, table.Y, table.Width, table.Height);
        IBrush bodyBrush = table.IsExternal
            ? ResolveBrush("SystemControlBackgroundChromeMediumLowBrush", Color.Parse("#F4F4F4"))
            : ResolveBrush("SystemControlBackgroundChromeMediumBrush", Color.Parse("#FFFFFF"));
        IBrush borderBrush = ResolveBrush("SystemControlForegroundBaseMediumLowBrush", Color.Parse("#8A8A8A"));
        IBrush headerBrush = table.IsExternal
            ? ResolveBrush("SystemControlForegroundBaseMediumBrush", Color.Parse("#6B7280"))
            : ResolveBrush("SystemAccentColor", Color.Parse("#2D6CDF"));
        IBrush textBrush = ResolveBrush("SystemControlForegroundBaseHighBrush", Color.Parse("#1B1B1B"));
        IBrush mutedBrush = ResolveBrush("SystemControlForegroundBaseMediumBrush", Color.Parse("#616161"));

        Pen borderPen = table.IsExternal
            ? new Pen(borderBrush, 1, new DashStyle([4d, 3d], 0))
            : new Pen(borderBrush, 1);
        context.DrawRectangle(bodyBrush, borderPen, rect, 6, 6);

        var headerRect = new Rect(table.X, table.Y, table.Width, SchemaDiagramLayout.HeaderHeight);
        context.DrawRectangle(headerBrush, null, headerRect, 6, 6);
        // Square off the header's bottom corners over the body fill.
        context.FillRectangle(headerBrush, new Rect(table.X, table.Y + SchemaDiagramLayout.HeaderHeight - 6, table.Width, 6));

        DrawText(context, table.Name, BoldTypeface, table.IsExternal ? 11 : 12, Brushes.White,
            new Point(table.X + 8, table.Y + 5));

        if (table.IsExternal)
        {
            var externalTag = new FormattedText(
                "EXT", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                MonoTypeface, 9, Brushes.White);
            context.DrawText(externalTag,
                new Point(table.X + table.Width - externalTag.Width - 8, table.Y + 8));
        }

        for (int i = 0; i < table.Columns.Count; i++)
        {
            string column = table.Columns[i];
            double rowY = table.Y + SchemaDiagramLayout.HeaderHeight + (i * SchemaDiagramLayout.RowHeight);
            bool isPk = table.PrimaryKeyColumns.Contains(column, StringComparer.OrdinalIgnoreCase);
            bool isFk = table.ForeignKeyColumns.Contains(column, StringComparer.OrdinalIgnoreCase);
            DrawText(context, column, isPk ? BoldTypeface : NormalTypeface, 11, textBrush,
                new Point(table.X + 8, rowY + 3));

            string? marker = isPk ? "PK" : isFk ? "FK" : null;
            if (marker is not null)
            {
                var markerText = new FormattedText(
                    marker, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    MonoTypeface, 10, isPk ? headerBrush : mutedBrush);
                context.DrawText(markerText,
                    new Point(table.X + table.Width - markerText.Width - 8, rowY + 4));
            }
        }
    }

    private static void DrawText(DrawingContext context, string text, Typeface typeface, double size, IBrush brush, Point origin)
    {
        var formatted = new FormattedText(
            text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush);
        context.DrawText(formatted, origin);
    }

    private IBrush ResolveBrush(string resourceKey, Color fallbackColor) =>
        this.TryFindResource(resourceKey, out object? value) && value is IBrush brush
            ? brush
            : new SolidColorBrush(fallbackColor);

    private SchemaDiagramTable? HitTableHeader(Point world)
    {
        if (Tables is null)
        {
            return null;
        }

        for (int i = Tables.Count - 1; i >= 0; i--)
        {
            SchemaDiagramTable table = Tables[i];
            var header = new Rect(table.X, table.Y, table.Width, SchemaDiagramLayout.HeaderHeight);
            if (header.Contains(world))
            {
                return table;
            }
        }

        return null;
    }

    private Point ScreenToWorld(Point screen) =>
        new((screen.X - _pan.X) / _zoom, (screen.Y - _pan.Y) / _zoom);

    private static int RowOf(SchemaDiagramTable table, string column)
    {
        for (int i = 0; i < table.Columns.Count; i++)
        {
            if (string.Equals(table.Columns[i], column, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0;
    }

    private static Dictionary<string, SchemaDiagramTable> BuildTableIndex(IReadOnlyList<SchemaDiagramTable> tables)
    {
        var index = new Dictionary<string, SchemaDiagramTable>(StringComparer.OrdinalIgnoreCase);
        foreach (SchemaDiagramTable table in tables)
        {
            if (table.ReferenceKeys.Count == 0)
            {
                index[table.Name] = table;
                continue;
            }

            foreach (string key in table.ReferenceKeys)
            {
                index[key] = table;
            }
        }

        return index;
    }

    /// <summary>
    /// Renders at the exact model coordinates for PNG export. The normal
    /// auto-fit path adds padding and centers the content, which would shift and
    /// clip an offscreen bitmap sized to the content extents.
    /// </summary>
    public void PrepareForExport()
    {
        _fitApplied = true;
        _fitTables = Tables;
        _zoom = 1;
        _pan = new Point(0, 0);
        _tablesByName = null;
    }

    private void EnsureFit(IReadOnlyList<SchemaDiagramTable> tables)
    {
        if (_fitApplied && ReferenceEquals(_fitTables, tables))
        {
            return;
        }

        _fitTables = tables;
        _tablesByName = null;
        _fitApplied = true;

        double contentWidth = 0;
        double contentHeight = 0;
        foreach (SchemaDiagramTable table in tables)
        {
            contentWidth = Math.Max(contentWidth, table.X + table.Width);
            contentHeight = Math.Max(contentHeight, table.Y + table.Height);
        }

        if (contentWidth <= 0 || contentHeight <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            _zoom = 1;
            _pan = new Point(0, 0);
            return;
        }

        _zoom = Math.Min(Bounds.Width / contentWidth, Bounds.Height / contentHeight);
        _zoom = Math.Clamp(_zoom, MinZoom, 1.5);
        _pan = new Point(
            Math.Max(8, (Bounds.Width - (contentWidth * _zoom)) / 2),
            Math.Max(8, (Bounds.Height - (contentHeight * _zoom)) / 2));
    }
}
