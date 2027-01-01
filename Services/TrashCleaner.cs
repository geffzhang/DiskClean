using DiskClean.Models;

namespace DiskClean.Services;

internal interface ITrashBackend
{
    bool SupportsCancellation { get; }
    Task<TrashCleanupReport> EmptyAsync(
        CancellationToken cancellationToken,
        IProgress<TrashCleanupProgress>? progress = null);
}

public sealed class TrashCleaner
{
    private readonly ITrashBackend _backend;

    public TrashCleaner()
        : this(CreateBackend())
    {
    }

    internal TrashCleaner(ITrashBackend backend) => _backend = backend;

    public bool SupportsCancellation => _backend.SupportsCancellation;

    public Task<TrashCleanupReport> EmptyAsync(
        CancellationToken cancellationToken,
        IProgress<TrashCleanupProgress>? progress = null) =>
        _backend.EmptyAsync(cancellationToken, progress);

    private static ITrashBackend CreateBackend()
    {
        if (PlatformInfo.IsWindows)
            return new DirectoryTrashBackend(
                WindowsTrashLocationResolver.ResolveCurrentUserLocations(),
                new SystemTrashFileSystem(),
                supportsCancellation: false);

        if (PlatformInfo.IsMac || PlatformInfo.IsLinux)
            return new DirectoryTrashBackend(
                TrashLocationResolver.ResolveCurrentUserLocations(),
                new SystemTrashFileSystem());

        throw new PlatformNotSupportedException("Trash cleanup is supported only on Windows, macOS, and Linux.");
    }
}
