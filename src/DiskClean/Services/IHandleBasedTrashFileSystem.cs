namespace DiskClean.Services;

internal interface ITrashDirectoryHandle : IDisposable
{
}

internal interface ITrashDirectoryEntry
{
    string DisplayName { get; }
    bool IsDirectory { get; }
    bool IsReparsePoint { get; }
}

internal interface IHandleBasedTrashFileSystem
{
    ITrashDirectoryHandle OpenRoot(string absolutePath);
    IEnumerable<ITrashDirectoryEntry> EnumerateEntries(ITrashDirectoryHandle directory);
    ITrashDirectoryHandle? TryOpenDirectory(
        ITrashDirectoryHandle parent,
        ITrashDirectoryEntry entry);
    void DeleteEntry(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry);
    void DeleteDirectory(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry);
}
