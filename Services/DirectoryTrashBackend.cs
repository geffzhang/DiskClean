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
    ITrashFileSystem fileSystem,
    bool supportsCancellation = true) : ITrashBackend
{
    public bool SupportsCancellation => supportsCancellation;

    public Task<TrashCleanupReport> EmptyAsync(
        CancellationToken cancellationToken,
        IProgress<TrashCleanupProgress>? progress = null) =>
        Task.Run(() => EmptyCore(cancellationToken, progress));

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
            foreach (var root in roots)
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

        foreach (var root in roots)
        {
            bool locationCounted = false;
            var locationFailures = new HashSet<TrashCleanupFailure>();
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
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        root,
                        "拒绝跟随废纸篓根目录上的符号链接或重解析点");
                    continue;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        root,
                        "标准废纸篓路径不是目录");
                    continue;
                }

                EmptyRoot(
                    root,
                    failures,
                    reportedFailures,
                    locationFailures,
                    ref deletedEntryCount,
                    ref processedEntryCount,
                    totalEntryCount: countComplete ? totalEntryCount : null,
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                if (!locationCounted)
                    locationCount++;
                RecordFailure(failures, reportedFailures, locationFailures, root, ex.Message);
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
        FileAttributes attributes;
        try
        {
            attributes = fileSystem.GetAttributes(root);
        }
        catch (FileNotFoundException)
        {
            return 0;
        }
        catch (DirectoryNotFoundException)
        {
            return 0;
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            countComplete = false;
            RecordFailure(failures, reportedFailures, null, root, ex.Message);
            return 0;
        }

        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory))
            != FileAttributes.Directory)
        {
            countComplete = false;
            return 0;
        }

        var stack = new Stack<CountingFrame>();
        long countedEntries = 0;
        try
        {
            try
            {
                stack.Push(new CountingFrame(
                    root,
                    fileSystem.EnumerateEntries(root).GetEnumerator()));
            }
            catch (Exception ex) when (IsFileSystemException(ex))
            {
                countComplete = false;
                RecordFailure(failures, reportedFailures, null, root, ex.Message);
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
                catch (Exception ex) when (IsFileSystemException(ex))
                {
                    countComplete = false;
                    RecordFailure(failures, reportedFailures, null, frame.Path, ex.Message);
                    stack.Pop().Entries.Dispose();
                    continue;
                }

                if (!hasEntry)
                {
                    stack.Pop().Entries.Dispose();
                    continue;
                }

                var entry = frame.Entries.Current;
                countedEntries++;
                scannedEntryCount++;
                reporter.ReportCounting(scannedEntryCount);

                try
                {
                    var entryAttributes = fileSystem.GetAttributes(entry);
                    if ((entryAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                        == FileAttributes.Directory)
                    {
                        stack.Push(new CountingFrame(
                            entry,
                            fileSystem.EnumerateEntries(entry).GetEnumerator()));
                    }
                }
                catch (Exception ex) when (IsFileSystemException(ex))
                {
                    countComplete = false;
                    RecordFailure(failures, reportedFailures, null, entry, ex.Message);
                }
            }
        }
        finally
        {
            while (stack.Count > 0)
                stack.Pop().Entries.Dispose();
        }

        return countedEntries;
    }

    private void EmptyRoot(
        string root,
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
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        frame.Path,
                        ex.Message);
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
                            RecordFailure(
                                failures,
                                reportedFailures,
                                locationFailures,
                                frame.Path,
                                ex.Message);
                            frame.HasFailure = true;
                        }
                    }

                    if (!frame.IsRoot)
                    {
                        ReportProcessedEntry(
                            ref processedEntryCount,
                            totalEntryCount,
                            ref snapshotMismatch,
                            reporter);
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
                        ReportProcessedEntry(
                            ref processedEntryCount,
                            totalEntryCount,
                            ref snapshotMismatch,
                            reporter);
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
                        ReportProcessedEntry(
                            ref processedEntryCount,
                            totalEntryCount,
                            ref snapshotMismatch,
                            reporter);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    RecordFailure(
                        failures,
                        reportedFailures,
                        locationFailures,
                        entry,
                        ex.Message);
                    frame.HasFailure = true;
                    ReportProcessedEntry(
                        ref processedEntryCount,
                        totalEntryCount,
                        ref snapshotMismatch,
                        reporter);
                }
            }
        }
        finally
        {
            while (stack.Count > 0)
                stack.Pop().Entries.Dispose();
        }
    }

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

    private sealed class CountingFrame(string path, IEnumerator<string> entries)
    {
        public string Path { get; } = path;
        public IEnumerator<string> Entries { get; } = entries;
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
