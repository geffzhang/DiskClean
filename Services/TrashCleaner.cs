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

    public TrashCleaner()
        : this(CreateBackend())
    {
    }

    internal TrashCleaner(ITrashBackend backend) => _backend = backend;

    public bool SupportsCancellation => _backend.SupportsCancellation;

    public Task<TrashCleanupReport> EmptyAsync(CancellationToken cancellationToken) =>
        _backend.EmptyAsync(cancellationToken);

    private static ITrashBackend CreateBackend()
    {
        if (PlatformInfo.IsWindows)
            return new WindowsTrashBackend(new WindowsRecycleBinApi());

        if (PlatformInfo.IsMac || PlatformInfo.IsLinux)
            return new DirectoryTrashBackend(
                TrashLocationResolver.ResolveCurrentUserLocations(),
                new SystemTrashFileSystem());

        throw new PlatformNotSupportedException("Trash cleanup is supported only on Windows, macOS, and Linux.");
    }
}
