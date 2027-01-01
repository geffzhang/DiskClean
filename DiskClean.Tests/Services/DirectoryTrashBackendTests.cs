using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class DirectoryTrashBackendTests
{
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
