using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class DirectoryTrashBackendTests
{
    [Fact]
    public void SupportsCancellation_UsesConfiguredPlatformBehavior()
    {
        using var sandbox = new TestDirectory();

        var backend = new DirectoryTrashBackend(
            [sandbox.Path],
            new SystemTrashFileSystem(),
            supportsCancellation: false);

        Assert.False(backend.SupportsCancellation);
    }

    [Fact]
    public void ReportWithFailuresIsNotSuccessful()
    {
        var report = new TrashCleanupReport(
            1,
            false,
            [new TrashCleanupFailure("trash-root", "access denied")]);

        Assert.False(report.Succeeded);
        Assert.True(report.HasLocations);
    }

    [Fact]
    public async Task EmptyAsync_RemovesContentsAndPreservesTrashRoot()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        var nested = Path.Combine(root, "files", "nested");
        Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(Path.Combine(nested, "item.txt"), "data");
        await File.WriteAllTextAsync(Path.Combine(root, "sibling.txt"), "sibling");

        var backend = new DirectoryTrashBackend([root], new SystemTrashFileSystem());
        var report = await backend.EmptyAsync(CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public async Task EmptyAsync_ReportsCountThenDeletionProgress()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        await File.WriteAllTextAsync(Path.Combine(root, "nested", "item.txt"), "data");
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend([root], new SystemTrashFileSystem())
            .EmptyAsync(CancellationToken.None, progress);

        Assert.True(report.Succeeded);
        Assert.Contains(progress.Items, item => item.Stage == TrashCleanupProgressStage.Counting);
        Assert.Contains(progress.Items, item =>
            item.Stage == TrashCleanupProgressStage.Deleting && item.TotalEntries == 2);
        Assert.Equal(2L, progress.Items[^1].ProcessedEntries);
    }

    [Fact]
    public async Task EmptyAsync_UsesUnknownTotalWhenCountingCannotEnumerate()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(
                [root],
                new DelegatingTrashFileSystem(enumerationFailure: root))
            .EmptyAsync(CancellationToken.None, progress);

        Assert.Contains(progress.Items, item =>
            item.Stage == TrashCleanupProgressStage.Deleting && item.TotalEntries is null);
        Assert.Contains(report.Failures, failure => failure.Location == root);
    }

    [Fact]
    public async Task EmptyAsync_CountsFailedEntryAsProcessed()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        var blocked = Path.Combine(root, "blocked.txt");
        await File.WriteAllTextAsync(blocked, "blocked");
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(
                [root],
                new DelegatingTrashFileSystem(failingFile: blocked))
            .EmptyAsync(CancellationToken.None, progress);

        Assert.Contains(report.Failures, failure => failure.Location == blocked);
        Assert.Equal(1L, progress.Items[^1].ProcessedEntries);
        Assert.Equal(0L, report.DeletedEntryCount);
    }

    [Fact]
    public async Task EmptyAsync_DoesNotMarkFailedParentDirectoryAsSnapshotMismatch()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        var nested = Path.Combine(root, "nested");
        Directory.CreateDirectory(nested);
        var blocked = Path.Combine(nested, "blocked.txt");
        await File.WriteAllTextAsync(blocked, "blocked");
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(
                [root],
                new DelegatingTrashFileSystem(failingFile: blocked))
            .EmptyAsync(CancellationToken.None, progress);

        Assert.False(report.ProgressSnapshotMismatch);
        Assert.Equal(2L, progress.Items[^1].ProcessedEntries);
        Assert.Equal(2L, progress.Items[^1].TotalEntries);
    }

    [Fact]
    public async Task EmptyAsync_InvalidatesSnapshotWhenEntriesChangeAfterCounting()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "first.txt"), "first");
        var added = false;
        var progress = new RecordingProgress<TrashCleanupProgress>(item =>
        {
            if (item.Stage == TrashCleanupProgressStage.Deleting && !added)
            {
                added = true;
                File.WriteAllText(Path.Combine(root, "added.txt"), "added");
            }
        });

        var report = await new DirectoryTrashBackend([root], new SystemTrashFileSystem())
            .EmptyAsync(CancellationToken.None, progress);

        Assert.True(report.ProgressSnapshotMismatch);
        Assert.Contains(progress.Items, item =>
            item.Stage == TrashCleanupProgressStage.Deleting && item.TotalEntries is null);
        Assert.Null(progress.Items[^1].TotalEntries);
        Assert.Equal(2L, progress.Items[^1].ProcessedEntries);
    }

    [Fact]
    public async Task EmptyAsync_CancellationDuringCountingDoesNotDelete()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        var item = Path.Combine(root, "keep.txt");
        await File.WriteAllTextAsync(item, "keep");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend([root], new SystemTrashFileSystem())
            .EmptyAsync(cancellation.Token, progress);

        Assert.True(report.Cancelled);
        Assert.True(File.Exists(item));
        Assert.DoesNotContain(progress.Items, value => value.Stage == TrashCleanupProgressStage.Deleting);
    }

    [Fact]
    public async Task EmptyAsync_CancellationTriggeredByCountingProgressDoesNotDelete()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        var item = Path.Combine(root, "keep.txt");
        await File.WriteAllTextAsync(item, "keep");
        using var cancellation = new CancellationTokenSource();
        var progress = new RecordingProgress<TrashCleanupProgress>(value =>
        {
            if (value.Stage == TrashCleanupProgressStage.Counting)
                cancellation.Cancel();
        });

        var report = await new DirectoryTrashBackend([root], new SystemTrashFileSystem())
            .EmptyAsync(cancellation.Token, progress);

        Assert.True(report.Cancelled);
        Assert.True(File.Exists(item));
        Assert.DoesNotContain(progress.Items, value => value.Stage == TrashCleanupProgressStage.Deleting);
    }

    [Fact]
    public async Task EmptyAsync_ReportsFailureAndContinuesWithSibling()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        var blocked = Path.Combine(root, "blocked.txt");
        var removable = Path.Combine(root, "removable.txt");
        await File.WriteAllTextAsync(blocked, "blocked");
        await File.WriteAllTextAsync(removable, "remove");

        var fileSystem = new DelegatingTrashFileSystem(failingFile: blocked);
        var report = await new DirectoryTrashBackend([root], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.False(report.Succeeded);
        Assert.True(report.HasPartialSuccess);
        Assert.Contains(report.Failures, failure => failure.Location == blocked);
        Assert.True(File.Exists(blocked));
        Assert.False(File.Exists(removable));
    }

    [Fact]
    public async Task EmptyAsync_ReportsInaccessibleTrashRootOnce()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);

        var fileSystem = new DelegatingTrashFileSystem(enumerationFailure: root);
        var report = await new DirectoryTrashBackend([root], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.Equal(1, report.LocationCount);
        Assert.True(report.FailedCompletely);
        Assert.Single(report.Failures);
        Assert.Equal(root, report.Failures[0].Location);
    }

    [Fact]
    public async Task EmptyAsync_ReturnsPartialResultWhenCancelledBetweenEntries()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "first.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(root, "second.txt"), "second");
        using var cancellation = new CancellationTokenSource();

        var fileSystem = new DelegatingTrashFileSystem(cancelAfterDelete: cancellation);
        var report = await new DirectoryTrashBackend([root], fileSystem)
            .EmptyAsync(cancellation.Token);

        Assert.True(report.Cancelled);
        Assert.False(report.Succeeded);
        Assert.NotEmpty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public async Task EmptyAsync_DoesNotEnumerateReparsePointContents()
    {
        using var sandbox = new TestDirectory();
        var root = Path.Combine(sandbox.Path, "trash");
        var link = Path.Combine(root, "link");
        var targetFile = Path.Combine(link, "must-remain.txt");
        Directory.CreateDirectory(link);
        await File.WriteAllTextAsync(targetFile, "outside");

        var fileSystem = new DelegatingTrashFileSystem(reparsePoint: link);
        var report = await new DirectoryTrashBackend([root], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.False(report.Succeeded);
        Assert.DoesNotContain(link, fileSystem.EnumeratedDirectories);
        Assert.True(File.Exists(targetFile));
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("DiskClean.Tests-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class RecordingProgress<T>(Action<T>? onReport = null) : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value)
        {
            Items.Add(value);
            onReport?.Invoke(value);
        }
    }

    private sealed class DelegatingTrashFileSystem(
        string? failingFile = null,
        CancellationTokenSource? cancelAfterDelete = null,
        string? reparsePoint = null,
        string? enumerationFailure = null) : ITrashFileSystem
    {
        private readonly SystemTrashFileSystem _inner = new();

        public List<string> EnumeratedDirectories { get; } = new();

        public IEnumerable<string> EnumerateEntries(string directory)
        {
            EnumeratedDirectories.Add(directory);
            if (directory == enumerationFailure)
                throw new UnauthorizedAccessException("test access denied");

            return _inner.EnumerateEntries(directory);
        }

        public FileAttributes GetAttributes(string path)
        {
            var attributes = _inner.GetAttributes(path);
            return path == reparsePoint ? attributes | FileAttributes.ReparsePoint : attributes;
        }

        public void DeleteFile(string path)
        {
            if (path == failingFile)
                throw new UnauthorizedAccessException("test access denied");

            _inner.DeleteFile(path);
            cancelAfterDelete?.Cancel();
        }

        public void DeleteDirectory(string path) => _inner.DeleteDirectory(path);
    }
}
