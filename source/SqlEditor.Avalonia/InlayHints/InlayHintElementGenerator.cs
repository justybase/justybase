using Avalonia.Media;
using JustyBase.Editor.InlineCompletion;
using JustyBase.NetezzaSqlParser.Authoring;

namespace JustyBase.Editor.InlayHints;

/// <summary>
/// Renders column-type inlay hints as zero-document-length, muted text after
/// the referenced column. Hints come from <see cref="NzInlayHintService"/>.
/// </summary>
public sealed class InlayHintElementGenerator : VisualLineElementGenerator
{
    private static readonly IBrush HintBrush = new SolidColorBrush(Color.FromArgb(190, 98, 128, 168));
    private readonly List<NzInlayHint> _hints = [];

    public bool HasHints => _hints.Count > 0;

    public IReadOnlyList<NzInlayHint> Hints => _hints;

    public void SetHints(IReadOnlyList<NzInlayHint>? hints)
    {
        _hints.Clear();
        if (hints is { Count: > 0 })
        {
            _hints.AddRange(hints);
            _hints.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));
        }
    }

    public void Clear() => _hints.Clear();

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var index = LowerBound(startOffset);
        return index < _hints.Count ? _hints[index].Offset : -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        var index = LowerBound(offset);
        if (index >= _hints.Count || _hints[index].Offset != offset)
        {
            return null;
        }

        try
        {
            return new GhostVisualLineElement(_hints[index].Label, HintBrush, fontFamily: null, fontSize: 0);
        }
#pragma warning disable CA1031
        catch
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private int LowerBound(int offset)
    {
        var low = 0;
        var high = _hints.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (_hints[middle].Offset < offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
