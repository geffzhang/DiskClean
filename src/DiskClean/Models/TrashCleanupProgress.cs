namespace DiskClean.Models;

public enum TrashCleanupProgressStage
{
    Counting,
    Deleting
}

public sealed record TrashCleanupProgress(
    TrashCleanupProgressStage Stage,
    long ProcessedEntries,
    long? TotalEntries,
    TimeSpan? EstimatedRemaining);
