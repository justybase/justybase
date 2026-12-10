using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.Services;

namespace JustyBase.Tests;

public sealed class SqlCompletionUsageTrackerTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "justybase-completion-usage", Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_directory, "completion-usage.json");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void RecordAcceptance_RaisesRankAndSurvivesReload()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        Assert.Equal(0, tracker.GetUsageRank(CompletionKind.Table, "DIMDATE"));

        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        int rank = tracker.GetUsageRank(CompletionKind.Table, "DIMDATE");
        Assert.True(rank > 0);
        tracker.Flush();

        using var reloaded = new SqlCompletionUsageTracker(FilePath, () => now);
        Assert.Equal(rank, reloaded.GetUsageRank(CompletionKind.Table, "DIMDATE"));
    }

    [Fact]
    public void FrequencyOutranksSingleUse()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        tracker.RecordAcceptance(CompletionKind.Table, "DIMACCOUNT");

        Assert.True(
            tracker.GetUsageRank(CompletionKind.Table, "DIMDATE") >
            tracker.GetUsageRank(CompletionKind.Table, "DIMACCOUNT"));
    }

    [Fact]
    public void RecencyBreaksFrequencyTies()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        tracker.RecordAcceptance(CompletionKind.Column, "OLD_COLUMN");
        now = now.AddDays(20);
        tracker.RecordAcceptance(CompletionKind.Column, "NEW_COLUMN");

        Assert.True(
            tracker.GetUsageRank(CompletionKind.Column, "NEW_COLUMN") >
            tracker.GetUsageRank(CompletionKind.Column, "OLD_COLUMN"));
    }

    [Fact]
    public void KindIsPartOfTheKey()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        tracker.RecordAcceptance(CompletionKind.Column, "SALARY");

        Assert.True(tracker.GetUsageRank(CompletionKind.Column, "SALARY") > 0);
        Assert.Equal(0, tracker.GetUsageRank(CompletionKind.Table, "SALARY"));
    }

    [Fact]
    public void CorruptFileIsIgnoredAndRewritten()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{ this is not json");
        using var tracker = new SqlCompletionUsageTracker(
            FilePath, () => new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(0, tracker.GetUsageRank(CompletionKind.Table, "DIMDATE"));
        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        tracker.Flush();

        using var reloaded = new SqlCompletionUsageTracker(
            FilePath, () => new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        Assert.True(reloaded.GetUsageRank(CompletionKind.Table, "DIMDATE") > 0);
    }

    [Fact]
    public void StaleEntriesAreDroppedOnLoad()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        tracker.Flush();

        using var later = new SqlCompletionUsageTracker(FilePath, () => now.AddDays(400));
        Assert.Equal(0, later.GetUsageRank(CompletionKind.Table, "DIMDATE"));
    }

    [Fact]
    public void CountsAreCapped()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        for (int i = 0; i < 700; i++)
        {
            tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");
        }

        Assert.InRange(
            tracker.GetUsageRank(CompletionKind.Table, "DIMDATE"),
            1,
            (500 * 100) + 100);
    }

    [Fact]
    public void DisposeStopsRecording()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var tracker = new SqlCompletionUsageTracker(FilePath, () => now);
        tracker.Dispose();

        tracker.RecordAcceptance(CompletionKind.Table, "DIMDATE");

        Assert.Equal(0, tracker.GetUsageRank(CompletionKind.Table, "DIMDATE"));
    }
}
