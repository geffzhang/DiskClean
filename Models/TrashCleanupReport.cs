namespace DiskClean.Models;

public sealed record TrashCleanupFailure(string Location, string Reason);

public sealed record TrashCleanupReport(
    int LocationCount,
    bool Cancelled,
    IReadOnlyList<TrashCleanupFailure> Failures)
{
    public bool Succeeded => !Cancelled && Failures.Count == 0;
    public bool HasLocations => LocationCount > 0;
}
