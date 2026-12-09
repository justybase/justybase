using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Rendering;

namespace JustyBase.Editor;

/// <summary>
/// Left editor margin showing bookmark ribbons on bookmarked lines. Clicking the
/// margin toggles the bookmark of the clicked line via <see cref="Toggled"/>.
/// </summary>
public sealed class BookmarkMargin : AbstractMargin
{
    private static readonly IBrush BookmarkBrush = new SolidColorBrush(Color.Parse("#D13438"));

    public BookmarkMargin()
    {
        Width = 14;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    /// <summary>Reports whether a 1-based document line carries a bookmark.</summary>
    public Func<int, bool>? IsBookmarked { get; set; }

    /// <summary>Invoked with the 1-based line number when the margin is clicked on that line.</summary>
    public Action<int>? Toggled { get; set; }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Width, double.IsFinite(availableSize.Height) ? Math.Max(0, availableSize.Height) : 0);

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (TextView?.Document is null || IsBookmarked is null || !TextView.VisualLinesValid)
        {
            return;
        }

        foreach (VisualLine visualLine in TextView.VisualLines)
        {
            int lineNumber = visualLine.FirstDocumentLine.LineNumber;
            if (!IsBookmarked(lineNumber))
            {
                continue;
            }

            double top = visualLine.VisualTop;
            double bottom = top + visualLine.Height;
            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(3, top + 1));
                ctx.LineTo(new Point(11, top + 1));
                ctx.LineTo(new Point(11, bottom - 1));
                ctx.LineTo(new Point(7, bottom - 5));
                ctx.LineTo(new Point(3, bottom - 1));
                ctx.EndFigure(true);
            }

            context.DrawGeometry(BookmarkBrush, null, geometry);
        }
    }

    // Pointer input is handled at the editor level (see SqlCodeEditor): the text
    // view's ScrollContentPresenter sits above custom margins in z-order, so margin
    // hit-testing alone would never deliver the click here.
}
