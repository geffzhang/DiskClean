namespace DiskClean.Models;

public sealed record TrashCleanupFailure(string Location, string Reason);

public sealed record TrashCleanupReport(
    int LocationCount,
    bool Cancelled,
    IReadOnlyList<TrashCleanupFailure> Failures)
{
    public bool Succeeded => !Cancelled && Failures.Count == 0;
    public bool HasLocations => LocationCount > 0;
    public int CompletedLocationCount { get; init; }
    public long DeletedEntryCount { get; init; }
    public bool ProgressSnapshotMismatch { get; init; }
    public bool HasPartialSuccess =>
        Failures.Count > 0 && (CompletedLocationCount > 0 || DeletedEntryCount > 0);
    public bool FailedCompletely => Failures.Count > 0 && !HasPartialSuccess;
}
