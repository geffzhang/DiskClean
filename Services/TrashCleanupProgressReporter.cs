using DiskClean.Models;

namespace DiskClean.Services;

internal sealed class TrashCleanupProgressReporter(
    IProgress<TrashCleanupProgress>? progress,
    TimeProvider? timeProvider = null)
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan EstimateWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinimumSampleWindow = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Queue<Sample> _samples = new();
    private long? _totalEntries;
    private long _lastReportTimestamp;
    private bool _hasReported;
    private TrashCleanupProgressStage _stage = TrashCleanupProgressStage.Counting;

    public void ReportCounting(long scannedEntries)
    {
        _stage = TrashCleanupProgressStage.Counting;
        Publish(scannedEntries, totalEntries: null, estimatedRemaining: null, force: false);
    }

    public void BeginDeletion(long? totalEntries)
    {
        if (totalEntries < 0)
            throw new ArgumentOutOfRangeException(nameof(totalEntries));

        _stage = TrashCleanupProgressStage.Deleting;
        _totalEntries = totalEntries;
        _samples.Clear();
        long timestamp = _timeProvider.GetTimestamp();
        _samples.Enqueue(new Sample(0, timestamp));
        Publish(0, _totalEntries, estimatedRemaining: null, force: true);
    }

    public void ReportDeletion(long processedEntries)
    {
        if (_totalEntries is { } totalEntries && processedEntries > totalEntries)
        {
            InvalidateSnapshot(processedEntries);
            return;
        }

        if (!CanPublish(force: false))
            return;

        var now = _timeProvider.GetTimestamp();
        PruneSamples(now);
        var remaining = EstimateRemaining(processedEntries, now);
        _samples.Enqueue(new Sample(processedEntries, now));
        Publish(processedEntries, _totalEntries, remaining, force: true);
    }

    public void InvalidateSnapshot(long processedEntries)
    {
        _stage = TrashCleanupProgressStage.Deleting;
        _totalEntries = null;
        _samples.Clear();
        Publish(processedEntries, totalEntries: null, estimatedRemaining: null, force: true);
    }

    public void Complete(long processedEntries, bool snapshotMismatch)
    {
        if (snapshotMismatch)
        {
            _totalEntries = null;
            _samples.Clear();
        }

        Publish(
            processedEntries,
            _stage == TrashCleanupProgressStage.Deleting ? _totalEntries : null,
            estimatedRemaining: null,
            force: true);
    }

    private TimeSpan? EstimateRemaining(long processedEntries, long timestamp)
    {
        if (_totalEntries is not { } totalEntries || totalEntries < processedEntries)
            return null;

        var first = _samples.Peek();
        var elapsed = _timeProvider.GetElapsedTime(first.Timestamp, timestamp);
        if (elapsed < MinimumSampleWindow
            || elapsed > EstimateWindow
            || processedEntries <= first.ProcessedEntries)
            return null;

        double entriesPerSecond =
            (processedEntries - first.ProcessedEntries) / elapsed.TotalSeconds;
        if (entriesPerSecond <= 0)
            return null;

        return TimeSpan.FromSeconds((totalEntries - processedEntries) / entriesPerSecond);
    }

    private void PruneSamples(long timestamp)
    {
        while (_samples.Count > 1
            && _timeProvider.GetElapsedTime(_samples.Peek().Timestamp, timestamp) > EstimateWindow)
        {
            _samples.Dequeue();
        }
    }

    private bool CanPublish(bool force)
    {
        if (progress is null)
            return false;
        if (force || !_hasReported)
            return true;

        return _timeProvider.GetElapsedTime(_lastReportTimestamp, _timeProvider.GetTimestamp())
            >= ReportInterval;
    }

    private void Publish(
        long processedEntries,
        long? totalEntries,
        TimeSpan? estimatedRemaining,
        bool force)
    {
        if (!CanPublish(force))
            return;

        progress!.Report(new TrashCleanupProgress(
            _stage,
            processedEntries,
            totalEntries,
            estimatedRemaining));
        _lastReportTimestamp = _timeProvider.GetTimestamp();
        _hasReported = true;
    }

    private sealed record Sample(long ProcessedEntries, long Timestamp);
}
