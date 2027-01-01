using DiskClean.Models;

namespace DiskClean.Services;

internal sealed class DirectoryTrashBackend(
    IReadOnlyList<string> roots,
    IHandleBasedTrashFileSystem fileSystem,
    bool supportsCancellation = true) : ITrashBackend
{
    public bool SupportsCancellation => supportsCancellation;

    public Task<TrashCleanupReport> EmptyAsync(
        CancellationToken cancellationToken,
        IProgress<TrashCleanupProgress>? progress = null)
    {
        var effectiveToken = supportsCancellation
            ? cancellationToken
            : CancellationToken.None;
        return Task.Run(() => EmptyCore(effectiveToken, progress));
    }

    private TrashCleanupReport EmptyCore(
        CancellationToken cancellationToken,
        IProgress<TrashCleanupProgress>? progress)
    {
        var failures = new List<TrashCleanupFailure>();
        var reportedFailures = new HashSet<TrashCleanupFailure>();
        int locationCount = 0;
        int completedLocationCount = 0;
        long deletedEntryCount = 0;
        long processedEntryCount = 0;
        long scannedEntryCount = 0;
        long totalEntryCount = 0;
        bool countComplete = true;
        bool snapshotMismatch = false;
        bool cancelled = false;
        var reporter = new TrashCleanupProgressReporter(progress);

        try
        {
            foreach (string root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                totalEntryCount += CountRoot(
                    root,
                    reporter,
                    cancellationToken,
                    ref scannedEntryCount,
                    ref countComplete,
                    failures,
                    reportedFailures);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            reporter.Complete(scannedEntryCount, snapshotMismatch: false);
            return new TrashCleanupReport(locationCount, true, failures)
            {
                DeletedEntryCount = deletedEntryCount
            };
        }

        reporter.BeginDeletion(countComplete ? totalEntryCount : null);

        foreach (string root in roots)
        {
            var locationFailures = new HashSet<TrashCleanupFailure>();
            ITrashDirectoryHandle rootHandle;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                rootHandle = fileSystem.OpenRoot(root);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
            catch (Exception exception) when (IsFileSystemException(exception))
            {
                locationCount++;
                RecordFailure(
                    failures,
                    reportedFailures,
                    locationFailures,
                    root,
                    exception.Message);
                continue;
            }

            locationCount++;
            using (rootHandle)
            {
                try
                {
                    EmptyRoot(
                        root,
                        rootHandle,
                        failures,
                        reportedFailures,
                        locationFailures,
                        ref deletedEntryCount,
                        ref processedEntryCount,
                        countComplete ? totalEntryCount : null,
                        ref snapshotMismatch,
                        reporter,
                        cancellationToken);
                    if (locationFailures.Count == 0)
                        completedLocationCount++;
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        root,
                        exception.Message);
                }
            }
        }

        if (!cancelled
            && countComplete
            && processedEntryCount != totalEntryCount)
        {
            snapshotMismatch = true;
        }

        reporter.Complete(processedEntryCount, snapshotMismatch);

        return new TrashCleanupReport(locationCount, cancelled, failures)
        {
            CompletedLocationCount = completedLocationCount,
            DeletedEntryCount = deletedEntryCount,
            ProgressSnapshotMismatch = snapshotMismatch
        };
    }

    private long CountRoot(
        string root,
        TrashCleanupProgressReporter reporter,
        CancellationToken cancellationToken,
        ref long scannedEntryCount,
        ref bool countComplete,
        List<TrashCleanupFailure> failures,
        HashSet<TrashCleanupFailure> reportedFailures)
    {
        ITrashDirectoryHandle rootHandle;
        try
        {
            rootHandle = fileSystem.OpenRoot(root);
        }
        catch (FileNotFoundException)
        {
            return 0;
        }
        catch (DirectoryNotFoundException)
        {
            return 0;
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            countComplete = false;
            RecordFailure(failures, reportedFailures, null, root, exception.Message);
            return 0;
        }

        using (rootHandle)
        {
            var stack = new Stack<CountingFrame>();
            long countedEntries = 0;
            try
            {
                try
                {
                    stack.Push(new CountingFrame(
                        root,
                        rootHandle,
                        fileSystem.EnumerateEntries(rootHandle).GetEnumerator(),
                        ownsHandle: false));
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    countComplete = false;
                    RecordFailure(failures, reportedFailures, null, root, exception.Message);
                    return 0;
                }

                while (stack.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var frame = stack.Peek();
                    bool hasEntry;
                    try
                    {
                        hasEntry = frame.Entries.MoveNext();
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        countComplete = false;
                        RecordFailure(
                            failures,
                            reportedFailures,
                            null,
                            frame.Path,
                            exception.Message);
                        stack.Pop().Dispose();
                        continue;
                    }

                    if (!hasEntry)
                    {
                        stack.Pop().Dispose();
                        continue;
                    }

                    var entry = frame.Entries.Current;
                    string entryPath = CombineDisplayPath(frame.Path, entry.DisplayName);
                    countedEntries++;
                    scannedEntryCount++;
                    reporter.ReportCounting(scannedEntryCount);

                    if (!entry.IsDirectory || entry.IsReparsePoint)
                        continue;

                    ITrashDirectoryHandle? childHandle = null;
                    try
                    {
                        childHandle = fileSystem.TryOpenDirectory(frame.Handle, entry);
                        if (childHandle is null)
                        {
                            countComplete = false;
                            RecordFailure(
                                failures,
                                reportedFailures,
                                null,
                                entryPath,
                                "无法安全打开目录进行统计");
                            continue;
                        }

                        var childEntries = fileSystem.EnumerateEntries(childHandle).GetEnumerator();
                        stack.Push(new CountingFrame(
                            entryPath,
                            childHandle,
                            childEntries,
                            ownsHandle: true));
                        childHandle = null;
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        countComplete = false;
                        RecordFailure(
                            failures,
                            reportedFailures,
                            null,
                            entryPath,
                            exception.Message);
                    }
                    finally
                    {
                        childHandle?.Dispose();
                    }
                }
            }
            finally
            {
                while (stack.Count > 0)
                    stack.Pop().Dispose();
            }

            return countedEntries;
        }
    }

    private void EmptyRoot(
        string root,
        ITrashDirectoryHandle rootHandle,
        List<TrashCleanupFailure> failures,
        HashSet<TrashCleanupFailure> reportedFailures,
        HashSet<TrashCleanupFailure> locationFailures,
        ref long deletedEntryCount,
        ref long processedEntryCount,
        long? totalEntryCount,
        ref bool snapshotMismatch,
        TrashCleanupProgressReporter reporter,
        CancellationToken cancellationToken)
    {
        var stack = new Stack<DirectoryFrame>();
        try
        {
            stack.Push(new DirectoryFrame(
                root,
                rootHandle,
                entry: null,
                fileSystem.EnumerateEntries(rootHandle).GetEnumerator(),
                isRoot: true,
                ownsHandle: false));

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
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        frame.Path,
                        exception.Message);
                    frame.HasFailure = true;
                    hasEntry = false;
                }

                if (!hasEntry)
                {
                    stack.Pop();
                    frame.Dispose();
                    if (!frame.IsRoot)
                    {
                        var parent = stack.Peek();
                        if (!frame.HasFailure)
                        {
                            try
                            {
                                fileSystem.DeleteDirectory(parent.Handle, frame.Entry!);
                                deletedEntryCount++;
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception exception) when (IsFileSystemException(exception))
                            {
                                RecordFailure(
                                    failures,
                                    reportedFailures,
                                    locationFailures,
                                    frame.Path,
                                    exception.Message);
                                frame.HasFailure = true;
                            }
                        }

                        ReportProcessedEntry(
                            ref processedEntryCount,
                            totalEntryCount,
                            ref snapshotMismatch,
                            reporter);
                        if (frame.HasFailure)
                            parent.HasFailure = true;
                    }

                    continue;
                }

                var entry = frame.Entries.Current;
                string entryPath = CombineDisplayPath(frame.Path, entry.DisplayName);
                if (entry.IsDirectory && !entry.IsReparsePoint)
                {
                    ITrashDirectoryHandle? childHandle = null;
                    try
                    {
                        childHandle = fileSystem.TryOpenDirectory(frame.Handle, entry);
                        if (childHandle is null)
                        {
                            throw new IOException("拒绝遍历无法安全打开的目录");
                        }

                        var childEntries = fileSystem.EnumerateEntries(childHandle).GetEnumerator();
                        stack.Push(new DirectoryFrame(
                            entryPath,
                            childHandle,
                            entry,
                            childEntries,
                            isRoot: false,
                            ownsHandle: true));
                        childHandle = null;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        RecordFailure(
                            failures,
                            reportedFailures,
                            locationFailures,
                            entryPath,
                            exception.Message);
                        frame.HasFailure = true;
                        ReportProcessedEntry(
                            ref processedEntryCount,
                            totalEntryCount,
                            ref snapshotMismatch,
                            reporter);
                    }
                    finally
                    {
                        childHandle?.Dispose();
                    }

                    continue;
                }

                try
                {
                    fileSystem.DeleteEntry(frame.Handle, entry);
                    deletedEntryCount++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception) when (IsFileSystemException(exception))
                {
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        entryPath,
                        exception.Message);
                    frame.HasFailure = true;
                }

                ReportProcessedEntry(
                    ref processedEntryCount,
                    totalEntryCount,
                    ref snapshotMismatch,
                    reporter);
            }
        }
        finally
        {
            while (stack.Count > 0)
                stack.Pop().Dispose();
        }
    }

    private static string CombineDisplayPath(string parent, string name) =>
        Path.Combine(parent, name);

    private static bool IsFileSystemException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or NotSupportedException;

    private static void RecordFailure(
        List<TrashCleanupFailure> failures,
        HashSet<TrashCleanupFailure> reportedFailures,
        HashSet<TrashCleanupFailure>? locationFailures,
        string location,
        string reason)
    {
        var failure = new TrashCleanupFailure(location, reason);
        locationFailures?.Add(failure);
        if (reportedFailures.Add(failure))
            failures.Add(failure);
    }

    private static void ReportProcessedEntry(
        ref long processedEntryCount,
        long? totalEntryCount,
        ref bool snapshotMismatch,
        TrashCleanupProgressReporter reporter)
    {
        processedEntryCount++;
        if (totalEntryCount is { } total && processedEntryCount > total && !snapshotMismatch)
        {
            snapshotMismatch = true;
            reporter.InvalidateSnapshot(processedEntryCount);
            return;
        }

        reporter.ReportDeletion(processedEntryCount);
    }

    private sealed class CountingFrame(
        string path,
        ITrashDirectoryHandle handle,
        IEnumerator<ITrashDirectoryEntry> entries,
        bool ownsHandle)
    {
        public string Path { get; } = path;
        public ITrashDirectoryHandle Handle { get; } = handle;
        public IEnumerator<ITrashDirectoryEntry> Entries { get; } = entries;

        public void Dispose()
        {
            try
            {
                Entries.Dispose();
            }
            finally
            {
                if (ownsHandle)
                    Handle.Dispose();
            }
        }
    }

    private sealed class DirectoryFrame(
        string path,
        ITrashDirectoryHandle handle,
        ITrashDirectoryEntry? entry,
        IEnumerator<ITrashDirectoryEntry> entries,
        bool isRoot,
        bool ownsHandle)
    {
        public string Path { get; } = path;
        public ITrashDirectoryHandle Handle { get; } = handle;
        public ITrashDirectoryEntry? Entry { get; } = entry;
        public IEnumerator<ITrashDirectoryEntry> Entries { get; } = entries;
        public bool IsRoot { get; } = isRoot;
        public bool HasFailure { get; set; }

        public void Dispose()
        {
            try
            {
                Entries.Dispose();
            }
            finally
            {
                if (ownsHandle)
                    Handle.Dispose();
            }
        }
    }
}
