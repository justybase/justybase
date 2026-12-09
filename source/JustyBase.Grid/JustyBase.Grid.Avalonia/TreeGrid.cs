using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace JustyBase.GridEngine.Avalonia;

/// <summary>An owner-drawn tree with a column header, expanders and icons, built on the same
/// rendering rules as <see cref="CellGrid"/>. It is the replacement shape for the schema tree and
/// schema search: only the visible rows are drawn, the caller supplies nodes and columns, and a
/// node's icon is resolved through <see cref="IconLookup"/>.</summary>
public sealed class TreeGrid : Control
{
    /// <summary>The compact row metrics the schema panes rely on.</summary>
    public const double RowHeight = 22;
    public const double HeaderHeight = 22;
    public const double Indent = 8;
    public const double ExpanderWidth = 16;
    private const double IconSize = 16;
    private const double CellPad = 6;
    private const double HeaderPad = 4;
    private const double MinColumnWidth = 28;
    private const double ResizeReach = 3;
    private static readonly Cursor SizeColumn = new(StandardCursorType.SizeWestEast);

    private readonly ScrollBar vertical = new() { Orientation = Orientation.Vertical, AllowAutoHide = true };
    private readonly ScrollBar horizontal = new() { Orientation = Orientation.Horizontal, AllowAutoHide = true };

    private IReadOnlyList<TreeGridNode> nodes = [];
    private IReadOnlyList<TreeGridColumn> columns = [];
    private List<TreeGridRow> rows = [];
    private double[] widths = [];
    private double?[] widthOverrides = [];
    private int maxLevel;
    private TreeGridNode? selected;
    private TreeGridNode? hovered;
    private TreeGridNode? tipped;
    private int sizing = -1;
    private int edgeHover = -1;
    private double sizingStartX;
    private double sizingStartWidth;
    private Vector scroll;
    private bool updatingBars;
    private bool showHeader = true;
    private Typeface plain = Typeface.Default;
    private Typeface semibold = new(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
    private Palette? palette;

    public TreeGrid()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "TreeGrid");
        VisualChildren.Add(vertical);
        VisualChildren.Add(horizontal);
        LogicalChildren.Add(vertical);
        LogicalChildren.Add(horizontal);
        vertical.PropertyChanged += OnScrollBarChanged;
        horizontal.PropertyChanged += OnScrollBarChanged;
        ActualThemeVariantChanged += (_, _) =>
        {
            palette = null;
            InvalidateVisual();
        };
        ResourcesChanged += (_, _) => FollowFont();
        FollowFont();
    }

    /// <summary>Raised when the chosen row moves, including when a rebuild clears it.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when Enter or Space is pressed on a leaf row.</summary>
    public event EventHandler? NodeActivated;

    public IReadOnlyList<TreeGridNode> Nodes
    {
        get => nodes;
        set
        {
            nodes = value ?? [];
            Refresh();
        }
    }

    public IReadOnlyList<TreeGridColumn> Columns
    {
        get => columns;
        set
        {
            columns = value ?? [];
            widths = [];
            widthOverrides = new double?[columns.Count];
            sizing = -1;
            Refresh();
        }
    }

    /// <summary>Whether the column header row is drawn.</summary>
    public bool ShowHeader
    {
        get => showHeader;
        set
        {
            if (showHeader == value)
            {
                return;
            }

            showHeader = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Resolves a node's icon key to the 16 px image drawn before its name.</summary>
    public Func<string, IImage?>? IconLookup { get; set; }

    /// <summary>The tooltip a row shows under the pointer, such as a schema object's comment.</summary>
    public Func<TreeGridNode, string?>? RowTip { get; set; }

    public TreeGridNode? SelectedNode
    {
        get => selected;
        set
        {
            if (ReferenceEquals(selected, value))
            {
                return;
            }

            selected = value;
            Reveal(value);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public int SelectedIndex => selected is null
        ? -1
        : rows.FindIndex(row => ReferenceEquals(row.Node, selected));

    /// <summary>The scroll offset the grid currently draws at.</summary>
    public Vector ScrollOffset => scroll;

    /// <summary>The rows currently flattened by expansion; a host reads them to test the tree.</summary>
    public IReadOnlyList<TreeGridRow> VisibleRows => rows;

    /// <summary>Moves the grid's scroll offset, clamped to its content.</summary>
    public void ScrollTo(Vector offset) => SetScroll(offset);

    /// <summary>Rebuilds the flattened rows after the caller changes expansion or children.</summary>
    public void Refresh()
    {
        rows = TreeGridRows.Flatten(nodes);
        maxLevel = 0;
        foreach (TreeGridRow row in rows)
        {
            maxLevel = Math.Max(maxLevel, row.Level);
        }

        if (hovered is not null && !rows.Any(row => ReferenceEquals(row.Node, hovered)))
        {
            hovered = null;
        }

        if (selected is not null && !rows.Any(row => ReferenceEquals(row.Node, selected)))
        {
            selected = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void ExpandAll() => SetExpanded(nodes, true);

    public void CollapseAll() => SetExpanded(nodes, false);

    /// <summary>Puts the first row at the top, as a host does when a search replaced the tree.</summary>
    public void ScrollToTop() => SetScroll(default);

    /// <summary>Scrolls a node into view without changing the selection.</summary>
    public void ScrollToNode(TreeGridNode node) => Reveal(node);

    private void SetExpanded(IEnumerable<TreeGridNode> items, bool expanded)
    {
        foreach (TreeGridNode node in items)
        {
            node.IsExpanded = expanded;
            SetExpanded(node.Children, expanded);
        }

        Refresh();
    }

    private void FollowFont()
    {
        FontFamily family = TextElement.GetFontFamily(this) ?? FontFamily.Default;
        plain = new Typeface(family);
        semibold = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
        InvalidateVisual();
    }

    private double BodyTop => showHeader ? HeaderHeight : 0;

    private Rect Body
    {
        get
        {
            double right = Bounds.Width - (vertical.IsVisible ? vertical.DesiredSize.Width : 0);
            double bottom = Bounds.Height - (horizontal.IsVisible ? horizontal.DesiredSize.Height : 0);
            return new Rect(0, BodyTop, Math.Max(0, right), Math.Max(0, bottom - BodyTop));
        }
    }

    private double ContentHeight => rows.Count * RowHeight;

    private double ContentWidth => ExpanderWidth + (maxLevel * Indent) + widths.Sum();

    /// <summary>A column's laid-out width in the current viewport.</summary>
    public double ColumnWidth(int position) =>
        position >= 0 && position < widths.Length ? widths[position] : 0;

    /// <summary>Restores a column's declared width after its header boundary was dragged.</summary>
    public void ResetColumnWidth(int position)
    {
        if (position < 0 || position >= widthOverrides.Length)
        {
            return;
        }

        widthOverrides[position] = null;
        RefreshWidths();
    }

    private void ResizeColumn(int position, double width)
    {
        if (position < 0 || position >= widthOverrides.Length)
        {
            return;
        }

        widthOverrides[position] = Math.Max(MinColumnWidth, width);
        RefreshWidths();
    }

    private void RefreshWidths()
    {
        ResolveWidths();
        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
    }

    private double ColumnLeft(int index)
    {
        double left = 0;
        for (int position = 0; position < index && position < widths.Length; position++)
        {
            left += widths[position];
        }

        return left;
    }

    private void ResolveWidths()
    {
        if (columns.Count == 0)
        {
            widths = [];
            return;
        }

        double available = Math.Max(0,
            Bounds.Width - (vertical.IsVisible ? vertical.DesiredSize.Width : 0) - ExpanderWidth - (maxLevel * Indent));
        int stars = 0;
        double fixedSum = 0;
        for (int index = 0; index < columns.Count; index++)
        {
            double? overridden = index < widthOverrides.Length ? widthOverrides[index] : null;
            if (overridden is double width)
            {
                fixedSum += width;
            }
            else if (double.IsNaN(columns[index].Width))
            {
                stars++;
            }
            else
            {
                fixedSum += columns[index].Width;
            }
        }

        double star = stars > 0 ? Math.Max(MinColumnWidth, (available - fixedSum) / stars) : 0;
        widths = new double[columns.Count];
        for (int index = 0; index < columns.Count; index++)
        {
            double? overridden = index < widthOverrides.Length ? widthOverrides[index] : null;
            widths[index] = overridden
                ?? (double.IsNaN(columns[index].Width) ? star : columns[index].Width);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        ResolveWidths();
        vertical.Measure(availableSize);
        horizontal.Measure(availableSize);
        return new Size(
            double.IsInfinity(availableSize.Width) ? Math.Max(ContentWidth, 160) : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? BodyTop + ContentHeight : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double barWidth = vertical.DesiredSize.Width;
        double barHeight = horizontal.DesiredSize.Height;
        ResolveWidths();
        bool tall = BodyTop + ContentHeight > finalSize.Height;
        bool wide = ContentWidth > finalSize.Width - (tall ? barWidth : 0);
        tall |= BodyTop + ContentHeight > finalSize.Height - (wide ? barHeight : 0);
        vertical.IsVisible = tall;
        horizontal.IsVisible = wide;
        vertical.Arrange(new Rect(finalSize.Width - barWidth, BodyTop, barWidth,
            Math.Max(0, finalSize.Height - BodyTop - (wide ? barHeight : 0))));
        horizontal.Arrange(new Rect(0, finalSize.Height - barHeight,
            Math.Max(0, finalSize.Width - (tall ? barWidth : 0)), barHeight));
        ResolveWidths();
        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        Palette colours = palette ??= Palette.From(this);
        context.FillRectangle(colours.Background, new Rect(Bounds.Size));
        if (columns.Count == 0)
        {
            return;
        }

        ResolveWidths();
        Rect body = Body;
        int first = Math.Min(rows.Count, (int)(scroll.Y / RowHeight));
        int last = Math.Min(rows.Count - 1, (int)((scroll.Y + body.Height) / RowHeight));
        using (context.PushClip(body))
        {
            for (int index = first; index <= last; index++)
            {
                DrawRow(context, index, rows[index], body, colours);
            }
        }

        if (showHeader)
        {
            DrawHeader(context, colours);
        }
    }

    private void DrawHeader(DrawingContext context, Palette colours)
    {
        Rect header = new(0, 0, Bounds.Width, HeaderHeight);
        context.FillRectangle(colours.Background, header);
        using (context.PushClip(header))
        {
            for (int position = 0; position < columns.Count; position++)
            {
                double left = ExpanderWidth + ColumnLeft(position) - scroll.X;
                Rect cell = new(left, 0, widths[position], HeaderHeight);
                using (context.PushClip(cell))
                {
                    var text = new FormattedText(columns[position].Header, CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight, semibold, 11, colours.Muted)
                    {
                        MaxTextWidth = Math.Max(1, cell.Width - (2 * HeaderPad)),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    context.DrawText(text, new Point(cell.X + HeaderPad,
                        Math.Round((HeaderHeight - text.Height) / 2)));
                }

                double edge = cell.Right;
                if (edge > ExpanderWidth && edge < Bounds.Width)
                {
                    bool active = sizing == position || edgeHover == position;
                    double thickness = active ? 2 : 1;
                    context.FillRectangle(active ? colours.Selection : colours.Line,
                        new Rect(edge - (thickness / 2), 0, thickness, HeaderHeight - 1));
                }
            }
        }

        context.FillRectangle(colours.Line, new Rect(0, HeaderHeight - 1, Bounds.Width, 1));
    }

    private void DrawRow(DrawingContext context, int index, TreeGridRow row, Rect body, Palette colours)
    {
        double y = body.Y + (index * RowHeight) - scroll.Y;
        var place = new Rect(0, y, body.Width, RowHeight);
        bool chosen = ReferenceEquals(row.Node, selected);
        if (chosen)
        {
            context.FillRectangle(colours.Selection, place);
        }
        else if (ReferenceEquals(row.Node, hovered))
        {
            context.FillRectangle(colours.Hover, place);
        }

        double rowLeft = body.X + (row.Level * Indent) - scroll.X;
        IBrush ink = chosen ? colours.SelectedText : colours.Text;
        IBrush weak = chosen ? colours.SelectedText : colours.Muted;
        if (row.Node.HasChildren)
        {
            DrawChevron(context, rowLeft + (ExpanderWidth / 2), y + (RowHeight / 2), row.Node.IsExpanded, weak);
        }

        if (row.Node.Emphasized)
        {
            DrawGroupRow(context, row, y, rowLeft + ExpanderWidth, ink, colours);
            return;
        }

        double gutter = ExpanderWidth + (row.Level * Indent);
        for (int position = 0; position < columns.Count; position++)
        {
            double left = gutter + ColumnLeft(position) - scroll.X;
            var cell = new Rect(left, y, widths[position], RowHeight);
            using (context.PushClip(cell))
            {
                if (position == 0)
                {
                    DrawFirstCell(context, row, cell, ink, colours);
                }
                else
                {
                    string text = columns[position].Text(row.Node);
                    if (text.Length > 0)
                    {
                        using (context.PushOpacity(columns[position].Opacity))
                        {
                            DrawCellText(context, text, cell, columns[position].RightAligned, plain,
                                columns[position].FontSize, ink);
                        }
                    }
                }
            }
        }
    }

    private void DrawGroupRow(DrawingContext context, TreeGridRow row, double y, double x, IBrush ink,
        Palette colours)
    {
        IImage? icon = string.IsNullOrEmpty(row.Node.IconKey) ? null : IconLookup?.Invoke(row.Node.IconKey);
        if (icon is not null)
        {
            context.DrawImage(icon, new Rect(x, y + ((RowHeight - IconSize) / 2), IconSize, IconSize));
            x += IconSize + CellPad;
        }

        double room = Bounds.Width - x - CellPad;
        if (room <= 0 || row.Node.Name.Length == 0)
        {
            return;
        }

        var text = new FormattedText(row.Node.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            semibold, 11, ink)
        {
            MaxTextWidth = room,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        context.DrawText(text, new Point(x, y + Math.Round((RowHeight - text.Height) / 2)));
    }

    private void DrawFirstCell(DrawingContext context, TreeGridRow row, Rect cell, IBrush ink, Palette colours)
    {
        string text = columns[0].Text(row.Node);
        double iconX = text.Length == 0
            ? cell.X + Math.Round((cell.Width - IconSize) / 2)
            : cell.X;
        IImage? icon = string.IsNullOrEmpty(row.Node.IconKey) ? null : IconLookup?.Invoke(row.Node.IconKey);
        if (icon is not null)
        {
            context.DrawImage(icon, new Rect(iconX, cell.Y + ((RowHeight - IconSize) / 2), IconSize, IconSize));
        }

        double x = cell.X + IconSize + CellPad;
        if (text.Length > 0)
        {
            DrawCellText(context, text, new Rect(x, cell.Y, Math.Max(0, cell.Right - x), RowHeight),
                columns[0].RightAligned, plain, 12, ink);
        }
    }

    private static void DrawCellText(DrawingContext context, string text, Rect cell, bool rightAligned,
        Typeface face, double size, IBrush ink)
    {
        double room = Math.Max(1, cell.Width - CellPad);
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            face, size, ink)
        {
            MaxTextWidth = room,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        double x = rightAligned
            ? cell.Right - CellPad - formatted.WidthIncludingTrailingWhitespace
            : cell.X;
        context.DrawText(formatted, new Point(Math.Max(cell.X, x),
            cell.Y + Math.Round((cell.Height - formatted.Height) / 2)));
    }

    private static void DrawChevron(DrawingContext context, double centerX, double centerY, bool expanded,
        IBrush brush)
    {
        var pen = new Pen(brush, 1.3);
        if (expanded)
        {
            context.DrawLine(pen, new Point(centerX - 3.5, centerY - 1.5), new Point(centerX, centerY + 2));
            context.DrawLine(pen, new Point(centerX, centerY + 2), new Point(centerX + 3.5, centerY - 1.5));
        }
        else
        {
            context.DrawLine(pen, new Point(centerX - 1.5, centerY - 3.5), new Point(centerX + 2, centerY));
            context.DrawLine(pen, new Point(centerX + 2, centerY), new Point(centerX - 1.5, centerY + 3.5));
        }
    }

    private void SetScroll(Vector offset)
    {
        scroll = ClampScroll(offset);
        UpdateScrollBars();
        InvalidateVisual();
    }

    private Vector ClampScroll(Vector value)
    {
        Rect body = Body;
        ResolveWidths();
        double maxX = Math.Max(0, ContentWidth - body.Width);
        double maxY = Math.Max(0, ContentHeight - body.Height);
        return new Vector(Math.Clamp(value.X, 0, maxX), Math.Clamp(value.Y, 0, maxY));
    }

    private void UpdateScrollBars()
    {
        updatingBars = true;
        Rect body = Body;
        vertical.Maximum = Math.Max(0, ContentHeight - body.Height);
        vertical.ViewportSize = body.Height;
        vertical.LargeChange = body.Height;
        vertical.SmallChange = RowHeight;
        vertical.Value = scroll.Y;
        horizontal.Maximum = Math.Max(0, ContentWidth - body.Width);
        horizontal.ViewportSize = body.Width;
        horizontal.LargeChange = body.Width;
        horizontal.SmallChange = 64;
        horizontal.Value = scroll.X;
        updatingBars = false;
    }

    private void OnScrollBarChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (updatingBars || e.Property != RangeBase.ValueProperty)
        {
            return;
        }

        SetScroll(sender == vertical ? new Vector(scroll.X, vertical.Value) : new Vector(horizontal.Value, scroll.Y));
    }

    private void Reveal(TreeGridNode? node)
    {
        if (node is null)
        {
            return;
        }

        int index = rows.FindIndex(row => ReferenceEquals(row.Node, node));
        if (index < 0)
        {
            return;
        }

        Rect body = Body;
        double top = index * RowHeight;
        double bottom = top + RowHeight;
        if (top < scroll.Y)
        {
            scroll = new Vector(scroll.X, top);
        }
        else if (bottom > scroll.Y + body.Height)
        {
            scroll = new Vector(scroll.X, bottom - body.Height);
        }

        scroll = ClampScroll(scroll);
        UpdateScrollBars();
    }

    private void Toggle(TreeGridRow row)
    {
        if (!row.Node.HasChildren)
        {
            return;
        }

        row.Node.IsExpanded = !row.Node.IsExpanded;
        Refresh();
    }

    private int RowAt(Point at)
    {
        Rect body = Body;
        if (!body.Contains(at))
        {
            return -1;
        }

        int index = (int)((at.Y - body.Y + scroll.Y) / RowHeight);
        return index >= 0 && index < rows.Count ? index : -1;
    }

    /// <summary>The header boundary under a point, the column it sizes; -1 for none.</summary>
    private int EdgeAt(Point at)
    {
        if (!showHeader || columns.Count == 0 || widths.Length != columns.Count ||
            at.Y < 0 || at.Y >= HeaderHeight)
        {
            return -1;
        }

        for (int position = 0; position < columns.Count; position++)
        {
            double right = ExpanderWidth + ColumnLeft(position) + widths[position] - scroll.X;
            if (right >= ExpanderWidth && right <= Bounds.Width && Math.Abs(right - at.X) <= ResizeReach)
            {
                return position;
            }
        }

        return -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        Point at = e.GetPosition(this);
        int edge = EdgeAt(at);
        if (edge >= 0 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (e.ClickCount == 2)
            {
                ResetColumnWidth(edge);
            }
            else
            {
                sizing = edge;
                sizingStartX = at.X;
                sizingStartWidth = widths[edge];
                Cursor = SizeColumn;
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        int index = RowAt(at);
        if (index < 0)
        {
            return;
        }

        TreeGridRow row = rows[index];
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            SelectedNode = row.Node;
            return;
        }

        double chevronLeft = Body.X + (row.Level * Indent) - scroll.X;
        if (at.X >= chevronLeft && at.X < chevronLeft + ExpanderWidth && row.Node.HasChildren)
        {
            Toggle(row);
            e.Handled = true;
            return;
        }

        SelectedNode = row.Node;
        if (e.ClickCount == 2)
        {
            if (row.Node.HasChildren)
            {
                Toggle(row);
            }
            else
            {
                NodeActivated?.Invoke(this, EventArgs.Empty);
            }
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point at = e.GetPosition(this);
        if (sizing >= 0)
        {
            ResizeColumn(sizing, sizingStartWidth + (at.X - sizingStartX));
            return;
        }

        int edge = EdgeAt(at);
        if (edge != edgeHover)
        {
            edgeHover = edge;
            Cursor = edge >= 0 ? SizeColumn : null;
            InvalidateVisual();
        }

        int index = RowAt(at);
        TreeGridNode? node = index >= 0 ? rows[index].Node : null;
        if (!ReferenceEquals(node, hovered))
        {
            hovered = node;
            InvalidateVisual();
        }

        if (!ReferenceEquals(node, tipped))
        {
            tipped = node;
            ToolTip.SetTip(this, node is null ? null : RowTip?.Invoke(node));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (sizing < 0)
        {
            return;
        }

        sizing = -1;
        e.Pointer.Capture(null);
        Cursor = EdgeAt(e.GetPosition(this)) >= 0 ? SizeColumn : null;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (edgeHover >= 0)
        {
            edgeHover = -1;
            Cursor = null;
            InvalidateVisual();
        }

        if (hovered is not null)
        {
            hovered = null;
            InvalidateVisual();
        }

        if (tipped is not null)
        {
            tipped = null;
            ToolTip.SetTip(this, null);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Vector delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0
            ? new Vector(e.Delta.Y, 0)
            : e.Delta;
        SetScroll(scroll - new Vector(delta.X * 64, delta.Y * RowHeight * 3));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (rows.Count == 0)
        {
            return;
        }

        int index = SelectedIndex;
        switch (e.Key)
        {
            case Key.Down:
                SelectAt(index < 0 ? 0 : Math.Min(rows.Count - 1, index + 1));
                e.Handled = true;
                break;
            case Key.Up:
                SelectAt(index < 0 ? 0 : Math.Max(0, index - 1));
                e.Handled = true;
                break;
            case Key.PageDown:
                SelectAt(Math.Min(rows.Count - 1, Math.Max(0, index) + Math.Max(1, (int)(Body.Height / RowHeight) - 1)));
                e.Handled = true;
                break;
            case Key.PageUp:
                SelectAt(Math.Max(0, Math.Max(0, index) - Math.Max(1, (int)(Body.Height / RowHeight) - 1)));
                e.Handled = true;
                break;
            case Key.Home:
                SelectAt(0);
                e.Handled = true;
                break;
            case Key.End:
                SelectAt(rows.Count - 1);
                e.Handled = true;
                break;
            case Key.Right:
                OpenOrStepIn(index);
                e.Handled = true;
                break;
            case Key.Left:
                CloseOrStepOut(index);
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Space:
                if (index >= 0 && rows[index].Node.HasChildren)
                {
                    Toggle(rows[index]);
                }
                else
                {
                    NodeActivated?.Invoke(this, EventArgs.Empty);
                }

                e.Handled = true;
                break;
        }
    }

    private void SelectAt(int index)
    {
        if (index < 0 || index >= rows.Count)
        {
            return;
        }

        SelectedNode = rows[index].Node;
    }

    private void OpenOrStepIn(int index)
    {
        if (index < 0 || index >= rows.Count)
        {
            return;
        }

        TreeGridRow row = rows[index];
        if (row.Node.HasChildren && !row.Node.IsExpanded)
        {
            Toggle(row);
        }
        else if (index + 1 < rows.Count && rows[index + 1].Level > row.Level)
        {
            SelectAt(index + 1);
        }
    }

    private void CloseOrStepOut(int index)
    {
        if (index < 0 || index >= rows.Count)
        {
            return;
        }

        TreeGridRow row = rows[index];
        if (row.Node.HasChildren && row.Node.IsExpanded)
        {
            Toggle(row);
            return;
        }

        for (int parent = index - 1; parent >= 0; parent--)
        {
            if (rows[parent].Level < row.Level)
            {
                SelectAt(parent);
                return;
            }
        }
    }

    private sealed record Palette(
        IBrush Background, IBrush Line, IBrush Text, IBrush Muted, IBrush Selection,
        IBrush SelectedText, IBrush Hover)
    {
        public static Palette From(Control control)
        {
            bool dark = control.ActualThemeVariant == ThemeVariant.Dark;
            IBrush Brush(string key, string darkColor, string lightColor)
            {
                if (control.TryFindResource(key, control.ActualThemeVariant, out object? found) && found is IBrush brush)
                {
                    return brush;
                }

                return new SolidColorBrush(Color.Parse(dark ? darkColor : lightColor));
            }

            return new Palette(
                Brush("ResultGridBackgroundBrush", "#1E1E1E", "#FCFCFD"),
                Brush("ResultGridLineBrush", "#2D2D30", "#D7D7D7"),
                Brush("ResultGridTextBrush", "#CCCCCC", "#1D252C"),
                Brush("ResultGridMutedBrush", "#858585", "#5F6C76"),
                Brush("TreeGridSelectionBrush", "#094771", "#0078D4"),
                Brush("TreeGridSelectionTextBrush", "#FFFFFF", "#FFFFFF"),
                Brush("TreeGridRowHoverBrush", "#2A2D2E", "#F2F4F6"));
        }
    }
}
