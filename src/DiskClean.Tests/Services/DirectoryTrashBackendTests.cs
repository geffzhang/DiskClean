using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class DirectoryTrashBackendTests
{
    [Fact]
    public void SupportsCancellation_UsesConfiguredPlatformBehavior()
    {
        var fileSystem = new FakeTrashFileSystem();
        fileSystem.AddRoot("trash");

        var backend = new DirectoryTrashBackend(
            ["trash"],
            fileSystem,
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
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddDirectory("files").AddDirectory("nested").AddFile("item.txt");
        root.AddFile("sibling.txt");

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.True(fileSystem.RootExists("trash"));
        Assert.Empty(root.Children);
        Assert.Equal(4L, report.DeletedEntryCount);
    }

    [Fact]
    public async Task EmptyAsync_ReportsCountThenDeletionProgress()
    {
        var fileSystem = new FakeTrashFileSystem();
        fileSystem.AddRoot("trash").AddDirectory("nested").AddFile("item.txt");
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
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
        var fileSystem = new FakeTrashFileSystem();
        fileSystem.AddRoot("trash");
        fileSystem.EnumerationFailures.Add("trash");
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None, progress);

        Assert.Contains(progress.Items, item =>
            item.Stage == TrashCleanupProgressStage.Deleting && item.TotalEntries is null);
        Assert.Contains(report.Failures, failure => failure.Location == "trash");
    }

    [Fact]
    public async Task EmptyAsync_CountsFailedEntryAsProcessed()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddFile("blocked.txt");
        fileSystem.FailingDeletePaths.Add(Path.Combine("trash", "blocked.txt"));
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None, progress);

        Assert.Contains(report.Failures, failure =>
            failure.Location == Path.Combine("trash", "blocked.txt"));
        Assert.Equal(1L, progress.Items[^1].ProcessedEntries);
        Assert.Equal(0L, report.DeletedEntryCount);
    }

    [Fact]
    public async Task EmptyAsync_DoesNotMarkFailedParentDirectoryAsSnapshotMismatch()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddDirectory("nested").AddFile("blocked.txt");
        fileSystem.FailingDeletePaths.Add(Path.Combine("trash", "nested", "blocked.txt"));
        var progress = new RecordingProgress<TrashCleanupProgress>();

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None, progress);

        Assert.False(report.ProgressSnapshotMismatch);
        Assert.Equal(2L, progress.Items[^1].ProcessedEntries);
        Assert.Equal(2L, progress.Items[^1].TotalEntries);
        Assert.Contains(report.Failures, failure =>
            failure.Location == Path.Combine("trash", "nested", "blocked.txt"));
    }

    [Fact]
    public async Task EmptyAsync_InvalidatesSnapshotWhenEntriesChangeAfterCounting()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddFile("first.txt");
        bool added = false;
        var progress = new RecordingProgress<TrashCleanupProgress>(item =>
        {
            if (item.Stage == TrashCleanupProgressStage.Deleting && !added)
            {
                added = true;
                root.AddFile("added.txt");
            }
        });

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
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
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        var item = root.AddFile("keep.txt");
        using var cancellation = new CancellationTokenSource();
        var progress = new RecordingProgress<TrashCleanupProgress>(value =>
        {
            if (value.Stage == TrashCleanupProgressStage.Counting)
                cancellation.Cancel();
        });

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(cancellation.Token, progress);

        Assert.True(report.Cancelled);
        Assert.Contains(item, root.Children);
        Assert.DoesNotContain(progress.Items, value =>
            value.Stage == TrashCleanupProgressStage.Deleting);
    }

    [Fact]
    public async Task EmptyAsync_IgnoresCancellationWhenCancellationIsUnsupported()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddFile("remove.txt");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var report = await new DirectoryTrashBackend(
                ["trash"],
                fileSystem,
                supportsCancellation: false)
            .EmptyAsync(cancellation.Token);

        Assert.False(report.Cancelled);
        Assert.Empty(root.Children);
        Assert.Equal(1L, report.DeletedEntryCount);
    }

    [Fact]
    public async Task EmptyAsync_ReportsFailureAndContinuesWithSibling()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddFile("blocked.txt");
        root.AddFile("removable.txt");
        fileSystem.FailingDeletePaths.Add(Path.Combine("trash", "blocked.txt"));

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.False(report.Succeeded);
        Assert.True(report.HasPartialSuccess);
        Assert.Contains(report.Failures, failure =>
            failure.Location == Path.Combine("trash", "blocked.txt"));
        Assert.Contains(root.Children, entry => entry.Name == "blocked.txt");
        Assert.DoesNotContain(root.Children, entry => entry.Name == "removable.txt");
    }

    [Fact]
    public async Task EmptyAsync_ReportsInaccessibleTrashRootOnce()
    {
        var fileSystem = new FakeTrashFileSystem();
        fileSystem.AddRoot("trash");
        fileSystem.InaccessibleRoots.Add("trash");

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.Equal(1, report.LocationCount);
        Assert.True(report.FailedCompletely);
        Assert.Single(report.Failures);
        Assert.Equal("trash", report.Failures[0].Location);
    }

    [Fact]
    public async Task EmptyAsync_ReturnsPartialResultWhenCancelledBetweenEntries()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddFile("first.txt");
        root.AddFile("second.txt");
        using var cancellation = new CancellationTokenSource();
        fileSystem.CancelAfterDelete = cancellation;

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(cancellation.Token);

        Assert.True(report.Cancelled);
        Assert.False(report.Succeeded);
        Assert.NotEmpty(root.Children);
    }

    [Fact]
    public async Task EmptyAsync_DoesNotTraverseReparsePointEntry()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        var junction = root.AddReparseDirectory("junction");
        junction.AddFile("outside.txt");

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.DoesNotContain(Path.Combine("trash", "junction"), fileSystem.EnumeratedDirectories);
        Assert.DoesNotContain(Path.Combine("trash", "junction"), fileSystem.TriedDirectories);
        Assert.Contains(Path.Combine("trash", "junction"), fileSystem.DeleteEntryCalls);
        Assert.Empty(root.Children);
    }

    [Fact]
    public async Task EmptyAsync_DeletesEntryWhenSafeDirectoryOpenFindsNoDirectory()
    {
        var fileSystem = new FakeTrashFileSystem();
        var root = fileSystem.AddRoot("trash");
        root.AddFile("unknown-type.txt");
        fileSystem.UnknownTypePaths.Add(Path.Combine("trash", "unknown-type.txt"));

        var report = await new DirectoryTrashBackend(["trash"], fileSystem)
            .EmptyAsync(CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.Empty(root.Children);
        Assert.Contains(Path.Combine("trash", "unknown-type.txt"), fileSystem.DeleteEntryCalls);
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

    private sealed class FakeTrashFileSystem : IHandleBasedTrashFileSystem
    {
        private readonly Dictionary<string, FakeDirectory> roots = new(StringComparer.Ordinal);

        public HashSet<string> InaccessibleRoots { get; } = new(StringComparer.Ordinal);
        public HashSet<string> EnumerationFailures { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FailingDeletePaths { get; } = new(StringComparer.Ordinal);
        public HashSet<string> UnknownTypePaths { get; } = new(StringComparer.Ordinal);
        public List<string> EnumeratedDirectories { get; } = [];
        public List<string> TriedDirectories { get; } = [];
        public List<string> DeleteEntryCalls { get; } = [];
        public CancellationTokenSource? CancelAfterDelete { get; set; }

        public FakeDirectory AddRoot(string path)
        {
            var root = new FakeDirectory(path, path, parent: null, isDirectory: true, isReparsePoint: false);
            roots.Add(path, root);
            return root;
        }

        public bool RootExists(string path) => roots.ContainsKey(path);

        public ITrashDirectoryHandle OpenRoot(string absolutePath)
        {
            if (InaccessibleRoots.Contains(absolutePath))
                throw new UnauthorizedAccessException("test access denied");
            if (!roots.TryGetValue(absolutePath, out var root))
                throw new DirectoryNotFoundException(absolutePath);

            return new FakeHandle(root);
        }

        public IEnumerable<ITrashDirectoryEntry> EnumerateEntries(ITrashDirectoryHandle directory)
        {
            var node = GetHandle(directory).Directory;
            EnumeratedDirectories.Add(node.Path);
            if (EnumerationFailures.Contains(node.Path))
                throw new UnauthorizedAccessException("test access denied");

            return node.Children
                .Select(child => (ITrashDirectoryEntry)new FakeEntry(child, this))
                .ToArray();
        }

        public ITrashDirectoryHandle? TryOpenDirectory(
            ITrashDirectoryHandle parent,
            ITrashDirectoryEntry entry)
        {
            var node = GetEntry(entry).Directory;
            TriedDirectories.Add(node.Path);
            if (!node.IsDirectory || node.IsReparsePoint)
                return null;

            return new FakeHandle(node);
        }

        public void DeleteEntry(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry)
        {
            var parentNode = GetHandle(parent).Directory;
            var node = GetEntry(entry).Directory;
            DeleteEntryCalls.Add(node.Path);
            FailDeleteIfConfigured(node.Path);
            Remove(parentNode, node);
            CancelAfterDelete?.Cancel();
        }

        public void DeleteDirectory(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry)
        {
            var parentNode = GetHandle(parent).Directory;
            var node = GetEntry(entry).Directory;
            FailDeleteIfConfigured(node.Path);
            if (node.Children.Count != 0)
                throw new IOException("test directory is not empty");
            Remove(parentNode, node);
            CancelAfterDelete?.Cancel();
        }

        private void FailDeleteIfConfigured(string path)
        {
            if (FailingDeletePaths.Contains(path))
                throw new UnauthorizedAccessException("test access denied");
        }

        private static void Remove(FakeDirectory parent, FakeDirectory node)
        {
            if (!parent.Children.Remove(node))
                throw new FileNotFoundException(node.Path);
        }

        private static FakeHandle GetHandle(ITrashDirectoryHandle handle) =>
            handle as FakeHandle
            ?? throw new ArgumentException("The handle belongs to another filesystem.");

        private static FakeEntry GetEntry(ITrashDirectoryEntry entry) =>
            entry as FakeEntry
            ?? throw new ArgumentException("The entry belongs to another filesystem.");

        private sealed class FakeHandle(FakeDirectory directory) : ITrashDirectoryHandle
        {
            public FakeDirectory Directory { get; } = directory;

            public void Dispose()
            {
            }
        }

        private sealed class FakeEntry(FakeDirectory directory, FakeTrashFileSystem fileSystem)
            : ITrashDirectoryEntry
        {
            public FakeDirectory Directory { get; } = directory;
            private FakeTrashFileSystem FileSystem { get; } = fileSystem;
            public string DisplayName => Directory.Name;
            public bool IsDirectory =>
                Directory.IsDirectory || FileSystem.UnknownTypePaths.Contains(Directory.Path);
            public bool IsReparsePoint => Directory.IsReparsePoint;
        }
    }

    private sealed class FakeDirectory(
        string name,
        string path,
        FakeDirectory? parent,
        bool isDirectory,
        bool isReparsePoint)
    {
        public string Name { get; } = name;
        public string Path { get; } = path;
        public FakeDirectory? Parent { get; } = parent;
        public bool IsDirectory { get; } = isDirectory;
        public bool IsReparsePoint { get; } = isReparsePoint;
        public List<FakeDirectory> Children { get; } = [];

        public FakeDirectory AddDirectory(string name) => AddChild(name, true, false);

        public FakeDirectory AddReparseDirectory(string name) => AddChild(name, true, true);

        public FakeDirectory AddFile(string name) => AddChild(name, false, false);

        private FakeDirectory AddChild(string name, bool isDirectory, bool isReparsePoint)
        {
            var child = new FakeDirectory(
                name,
                System.IO.Path.Combine(Path, name),
                this,
                isDirectory,
                isReparsePoint);
            Children.Add(child);
            return child;
        }
    }
}
