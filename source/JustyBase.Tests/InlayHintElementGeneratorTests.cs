using JustyBase.Editor.InlayHints;
using JustyBase.NetezzaSqlParser.Authoring;

namespace JustyBase.Tests;

public sealed class InlayHintElementGeneratorTests
{
    [Fact]
    public void SetHints_OrdersAndFindsOffsets()
    {
        var generator = new InlayHintElementGenerator();
        generator.SetHints(
        [
            new NzInlayHint(30, " VARCHAR(10)", "t.c: VARCHAR(10)"),
            new NzInlayHint(10, " INT4", "t.c: INT4")
        ]);

        Assert.True(generator.HasHints);
        Assert.Equal(10, generator.GetFirstInterestedOffset(0));
        Assert.Equal(10, generator.GetFirstInterestedOffset(10));
        Assert.Equal(30, generator.GetFirstInterestedOffset(11));
        Assert.Equal(-1, generator.GetFirstInterestedOffset(31));
    }

    [Fact]
    public void ConstructElement_ReturnsZeroDocumentLengthHint()
    {
        var generator = new InlayHintElementGenerator();
        generator.SetHints([new NzInlayHint(12, " INT4", "t.c: INT4")]);

        var element = generator.ConstructElement(12);

        Assert.NotNull(element);
        Assert.Equal(0, element!.DocumentLength);
        Assert.True(element.VisualLength > 0);
        Assert.Null(generator.ConstructElement(13));
    }

    [Fact]
    public void Clear_RemovesEveryHint()
    {
        var generator = new InlayHintElementGenerator();
        generator.SetHints([new NzInlayHint(5, " INT4", "t.c: INT4")]);

        generator.Clear();

        Assert.False(generator.HasHints);
        Assert.Equal(-1, generator.GetFirstInterestedOffset(0));
    }
}
