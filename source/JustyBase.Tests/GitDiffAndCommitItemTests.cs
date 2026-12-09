using JustyBase.Core.Git;
using JustyBase.ViewModels;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Tests;

public sealed class GitDiffAndCommitItemTests
{
    [Fact]
    public void DiffLineBuilder_marks_changed_words_on_modified_lines()
    {
        (List<DiffLineViewModel> oldLines, List<DiffLineViewModel> newLines) =
            DiffLineBuilder.Build("hello brave world\nsame line\n", "hello new world\nsame line\n");

        DiffLineViewModel modifiedOld = oldLines[0];
        Assert.Equal("Modified", modifiedOld.Type);
        Assert.Contains(modifiedOld.Segments, s => s.Type == "Deleted" && s.Text == "brave");
        Assert.Contains(modifiedOld.Segments, s => s.Type == "Unchanged" && s.Text == "hello");

        DiffLineViewModel modifiedNew = newLines[0];
        Assert.Equal("Modified", modifiedNew.Type);
        Assert.Contains(modifiedNew.Segments, s => s.Type == "Inserted" && s.Text == "new");

        Assert.Equal("Unchanged", oldLines[1].Type);
        Assert.DoesNotContain(oldLines[1].Segments, s => s.Type is "Deleted" or "Inserted");
    }

    [Fact]
    public void DiffLineBuilder_word_ranges_cover_only_changed_pieces()
    {
        (List<IReadOnlyList<DiffWordRange>> oldRanges, List<IReadOnlyList<DiffWordRange>> newRanges) =
            DiffLineBuilder.BuildWordRanges("hello brave world\n", "hello new world\n");

        DiffWordRange deleted = Assert.Single(oldRanges[0]);
        Assert.False(deleted.IsInserted);
        Assert.Equal("brave", "hello brave world".Substring(deleted.Offset, deleted.Length));

        DiffWordRange inserted = Assert.Single(newRanges[0]);
        Assert.True(inserted.IsInserted);
        Assert.Equal("new", "hello new world".Substring(inserted.Offset, inserted.Length));
    }

    [Fact]
    public void GitCommitItem_from_maps_parents_decorations_and_signature()
    {
        var info = new GitCommitInfo(
            Hash: "abcdef1234567890",
            ShortHash: "abcdef1",
            Author: "Alice",
            AuthorDate: new DateTimeOffset(2024, 1, 15, 10, 0, 0, TimeSpan.FromHours(1)),
            Subject: "feat: panel")
        {
            Parents = ["9999aaaabbbbcccc"],
            Decorations = "(HEAD -> main, origin/main, tag: v1.0)",
            SignatureStatus = GitSignatureStatus.Good,
        };

        GitCommitItem item = GitCommitItem.From(info, isCurrent: true, branchLabel: "main");

        Assert.Equal(["9999aaaabbbbcccc"], item.Parents);
        Assert.True(item.HasSignature);
        Assert.Equal("Signed", item.SignatureBadgeText);
        Assert.Equal(GitSignatureStatus.Good, item.SignatureStatus);

        // The HEAD decoration duplicates the branch badge and is filtered out.
        Assert.Equal(2, item.Decorations.Count);
        Assert.Equal("origin/main", item.Decorations[0].Label);
        Assert.Equal(GitDecorationKind.RemoteBranch, item.Decorations[0].Kind);
        Assert.Equal("v1.0", item.Decorations[1].Label);
        Assert.Equal(GitDecorationKind.Tag, item.Decorations[1].Kind);
        Assert.True(item.HasDecorations);
    }

    [Fact]
    public void GitCommitItem_from_without_signature_hides_badge()
    {
        var info = new GitCommitInfo(
            Hash: "1111222233334444",
            ShortHash: "1111222",
            Author: "Bob",
            AuthorDate: DateTimeOffset.UnixEpoch,
            Subject: "fix");

        GitCommitItem item = GitCommitItem.From(info);

        Assert.False(item.HasSignature);
        Assert.False(item.HasDecorations);
        Assert.Empty(item.Parents);
    }
}
