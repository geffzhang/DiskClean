using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class TrashCleanupProgressReporterTests
{
    [Fact]
    public void ReportsCountingAndDeletionStages()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);

        reporter.ReportCounting(4);
        reporter.BeginDeletion(10);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        reporter.ReportDeletion(2);

        Assert.Equal(TrashCleanupProgressStage.Counting, progress.Items[0].Stage);
        Assert.Equal(4L, progress.Items[0].ProcessedEntries);
        Assert.Null(progress.Items[0].TotalEntries);
        Assert.Equal(TrashCleanupProgressStage.Deleting, progress.Items[1].Stage);
        Assert.Equal(10L, progress.Items[1].TotalEntries);
        Assert.Equal(2L, progress.Items[2].ProcessedEntries);
    }

    [Fact]
    public void DoesNotEstimateEtaBeforeMinimumSampleWindow()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);
        reporter.BeginDeletion(100);

        clock.Advance(TimeSpan.FromSeconds(1));
        reporter.ReportDeletion(2);

        Assert.Null(progress.Items[^1].EstimatedRemaining);
    }

    [Fact]
    public void ThrottlesRoutineUpdatesTo250Milliseconds()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);

        reporter.ReportCounting(1);
        reporter.ReportCounting(2);
        clock.Advance(TimeSpan.FromMilliseconds(249));
        reporter.ReportCounting(3);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        reporter.ReportCounting(4);

        Assert.Equal([1L, 4L], progress.Items.Select(item => item.ProcessedEntries));
    }

    [Fact]
    public void EstimatesRemainingFromRecentProcessingRate()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);
        reporter.BeginDeletion(100);

        clock.Advance(TimeSpan.FromSeconds(2));
        reporter.ReportDeletion(2);

        Assert.Equal(TimeSpan.FromSeconds(98), progress.Items[^1].EstimatedRemaining);
    }

    [Fact]
    public void EstimatesEtaUsingRecentWindowAfterLongOperation()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);
        reporter.BeginDeletion(1000);

        clock.Advance(TimeSpan.FromSeconds(2));
        reporter.ReportDeletion(20);
        clock.Advance(TimeSpan.FromSeconds(10));
        reporter.ReportDeletion(220);

        Assert.Equal(TimeSpan.FromSeconds(39), progress.Items[^1].EstimatedRemaining);
    }

    [Fact]
    public void DoesNotEstimateEtaFromSamplesOlderThanWindow()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);
        reporter.BeginDeletion(1000);

        clock.Advance(TimeSpan.FromSeconds(2));
        reporter.ReportDeletion(20);
        clock.Advance(TimeSpan.FromSeconds(11));
        reporter.ReportDeletion(40);

        Assert.Null(progress.Items[^1].EstimatedRemaining);
    }

    [Fact]
    public void InvalidateSnapshotImmediatelyRemovesTotalAndEta()
    {
        var clock = new ManualTimeProvider();
        var progress = new RecordingProgress<TrashCleanupProgress>();
        var reporter = new TrashCleanupProgressReporter(progress, clock);
        reporter.BeginDeletion(1);

        reporter.ReportDeletion(2);

        Assert.Null(progress.Items[^1].TotalEntries);
        Assert.Null(progress.Items[^1].EstimatedRemaining);
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value) => Items.Add(value);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }
}
