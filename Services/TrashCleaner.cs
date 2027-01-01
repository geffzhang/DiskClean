using DiskClean.Models;

namespace DiskClean.Services;

internal interface ITrashBackend
{
    bool SupportsCancellation { get; }
    Task<TrashCleanupReport> EmptyAsync(CancellationToken cancellationToken);
}

public sealed class TrashCleaner
{
    private readonly ITrashBackend _backend;

    internal TrashCleaner(ITrashBackend backend) => _backend = backend;

    public bool SupportsCancellation => _backend.SupportsCancellation;

    public Task<TrashCleanupReport> EmptyAsync(CancellationToken cancellationToken) =>
        _backend.EmptyAsync(cancellationToken);
}
