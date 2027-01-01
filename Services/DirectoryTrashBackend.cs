using DiskClean.Models;

namespace DiskClean.Services;

internal interface ITrashFileSystem
{
    IEnumerable<string> EnumerateEntries(string directory);
    FileAttributes GetAttributes(string path);
    void DeleteFile(string path);
    void DeleteDirectory(string path);
}

internal sealed class SystemTrashFileSystem : ITrashFileSystem
{
    public IEnumerable<string> EnumerateEntries(string directory) =>
        Directory.EnumerateFileSystemEntries(directory);

    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteDirectory(string path) => Directory.Delete(path);
}

internal sealed class DirectoryTrashBackend(
    IReadOnlyList<string> roots,
    ITrashFileSystem fileSystem) : ITrashBackend
{
    public bool SupportsCancellation => true;

    public Task<TrashCleanupReport> EmptyAsync(CancellationToken cancellationToken) =>
        Task.Run(() => EmptyCore(cancellationToken));

    private TrashCleanupReport EmptyCore(CancellationToken cancellationToken)
    {
        var failures = new List<TrashCleanupFailure>();
        int locationCount = 0;
        int completedLocationCount = 0;
        long deletedEntryCount = 0;
        bool cancelled = false;

        foreach (var root in roots)
        {
            bool locationCounted = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                FileAttributes attributes;
                try
                {
                    attributes = fileSystem.GetAttributes(root);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }

                locationCount++;
                locationCounted = true;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    failures.Add(new TrashCleanupFailure(root, "拒绝跟随废纸篓根目录上的符号链接或重解析点"));
                    continue;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    failures.Add(new TrashCleanupFailure(root, "标准废纸篓路径不是目录"));
                    continue;
                }

                int failureCountBefore = failures.Count;
                EmptyRoot(root, failures, ref deletedEntryCount, cancellationToken);
                if (failures.Count == failureCountBefore)
                    completedLocationCount++;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (!locationCounted)
                    locationCount++;
                failures.Add(new TrashCleanupFailure(root, ex.Message));
            }
        }

        return new TrashCleanupReport(locationCount, cancelled, failures)
        {
            CompletedLocationCount = completedLocationCount,
            DeletedEntryCount = deletedEntryCount
        };
    }

    private void EmptyRoot(
        string root,
        List<TrashCleanupFailure> failures,
        ref long deletedEntryCount,
        CancellationToken cancellationToken)
    {
        var stack = new Stack<DirectoryFrame>();
        try
        {
            stack.Push(new DirectoryFrame(
                root,
                fileSystem.EnumerateEntries(root).GetEnumerator(),
                isRoot: true));

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var frame = stack.Peek();
                bool hasEntry;
                try
                {
                    hasEntry = frame.Entries.MoveNext();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    failures.Add(new TrashCleanupFailure(frame.Path, ex.Message));
                    frame.HasFailure = true;
                    hasEntry = false;
                }

                if (!hasEntry)
                {
                    stack.Pop();
                    frame.Entries.Dispose();
                    if (!frame.IsRoot && !frame.HasFailure)
                    {
                        try
                        {
                            fileSystem.DeleteDirectory(frame.Path);
                            deletedEntryCount++;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                        {
                            failures.Add(new TrashCleanupFailure(frame.Path, ex.Message));
                            frame.HasFailure = true;
                        }
                    }

                    if (frame.HasFailure && stack.Count > 0)
                        stack.Peek().HasFailure = true;
                    continue;
                }

                var entry = frame.Entries.Current;
                try
                {
                    var attributes = fileSystem.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if ((attributes & FileAttributes.Directory) != 0)
                            fileSystem.DeleteDirectory(entry);
                        else
                            fileSystem.DeleteFile(entry);
                        deletedEntryCount++;
                    }
                    else if ((attributes & FileAttributes.Directory) != 0)
                    {
                        stack.Push(new DirectoryFrame(
                            entry,
                            fileSystem.EnumerateEntries(entry).GetEnumerator(),
                            isRoot: false));
                    }
                    else
                    {
                        fileSystem.DeleteFile(entry);
                        deletedEntryCount++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    failures.Add(new TrashCleanupFailure(entry, ex.Message));
                    frame.HasFailure = true;
                }
            }
        }
        finally
        {
            while (stack.Count > 0)
                stack.Pop().Entries.Dispose();
        }
    }

    private sealed class DirectoryFrame(
        string path,
        IEnumerator<string> entries,
        bool isRoot)
    {
        public string Path { get; } = path;
        public IEnumerator<string> Entries { get; } = entries;
        public bool IsRoot { get; } = isRoot;
        public bool HasFailure { get; set; }
    }
}
