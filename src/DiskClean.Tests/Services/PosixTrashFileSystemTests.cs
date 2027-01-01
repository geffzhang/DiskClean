using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class PosixTrashFileSystemTests
{
    [Fact]
    public void OpenRoot_RejectsSymlinkInAncestorPath()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        using var sandbox = new TestDirectory();
        var target = Path.Combine(sandbox.Path, "target");
        var trash = Path.Combine(target, "trash");
        Directory.CreateDirectory(trash);
        var linked = Path.Combine(sandbox.Path, "linked");
        Directory.CreateSymbolicLink(linked, target);

        var exception = Record.Exception(() =>
            new PosixTrashFileSystem().OpenRoot(Path.Combine(linked, "trash")));

        Assert.True(exception is IOException or UnauthorizedAccessException);
    }

    [Fact]
    public void DeleteEntry_RemovesSymlinkWithoutTouchingTarget()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        using var sandbox = new TestDirectory();
        var trash = Path.Combine(sandbox.Path, "trash");
        var target = Path.Combine(sandbox.Path, "target");
        Directory.CreateDirectory(trash);
        Directory.CreateDirectory(target);
        var sentinel = Path.Combine(target, "sentinel.txt");
        File.WriteAllText(sentinel, "keep");
        var link = Path.Combine(trash, "link");
        Directory.CreateSymbolicLink(link, target);
        var fileSystem = new PosixTrashFileSystem();

        using var root = fileSystem.OpenRoot(trash);
        var entry = Assert.Single(fileSystem.EnumerateEntries(root));

        fileSystem.DeleteEntry(root, entry);

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public void EnumerateEntries_RemainsAnchoredAfterRootPathReplacement()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        using var sandbox = new TestDirectory();
        var trash = Path.Combine(sandbox.Path, "trash");
        var movedTrash = Path.Combine(sandbox.Path, "moved-trash");
        var outside = Path.Combine(sandbox.Path, "outside");
        Directory.CreateDirectory(trash);
        Directory.CreateDirectory(outside);
        var originalEntry = Path.Combine(trash, "original.txt");
        var sentinel = Path.Combine(outside, "sentinel.txt");
        File.WriteAllText(originalEntry, "remove");
        File.WriteAllText(sentinel, "keep");
        var fileSystem = new PosixTrashFileSystem();

        using var root = fileSystem.OpenRoot(trash);
        Directory.Move(trash, movedTrash);
        Directory.CreateSymbolicLink(trash, outside);

        var entry = Assert.Single(fileSystem.EnumerateEntries(root));
        fileSystem.DeleteEntry(root, entry);

        Assert.True(File.Exists(sentinel));
        Assert.False(File.Exists(Path.Combine(movedTrash, "original.txt")));
    }

    [Fact]
    public void TryOpenDirectory_RejectsNestedProcMount()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var fileSystem = new PosixTrashFileSystem();
        using var root = fileSystem.OpenRoot("/");
        var procEntry = Assert.Single(
            fileSystem.EnumerateEntries(root),
            entry => entry.DisplayName == "proc");

        using var procMount = fileSystem.TryOpenDirectory(root, procEntry);

        Assert.Null(procMount);
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("DiskClean.Tests-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
