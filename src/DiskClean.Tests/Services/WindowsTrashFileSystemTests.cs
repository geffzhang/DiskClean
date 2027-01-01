using System.Diagnostics;
using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class WindowsTrashFileSystemTests
{
    [Fact]
    public void OpenRoot_RejectsReparsePointInAncestorPath()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var sandbox = new TestDirectory();
        var target = Path.Combine(sandbox.Path, "target");
        var trash = Path.Combine(target, "trash");
        Directory.CreateDirectory(trash);
        var linked = Path.Combine(sandbox.Path, "linked");
        sandbox.CreateJunction(linked, target);

        var exception = Record.Exception(() =>
            new WindowsTrashFileSystem().OpenRoot(Path.Combine(linked, "trash")));

        Assert.True(exception is IOException or UnauthorizedAccessException);
    }

    [Fact]
    public void DeleteEntry_RemovesDirectoryJunctionWithoutTouchingTarget()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var sandbox = new TestDirectory();
        var trash = Path.Combine(sandbox.Path, "trash");
        var target = Path.Combine(sandbox.Path, "target");
        Directory.CreateDirectory(trash);
        Directory.CreateDirectory(target);
        var sentinel = Path.Combine(target, "sentinel.txt");
        File.WriteAllText(sentinel, "keep");
        var junction = Path.Combine(trash, "junction");
        sandbox.CreateJunction(junction, target);
        var fileSystem = new WindowsTrashFileSystem();

        using var root = fileSystem.OpenRoot(trash);
        var entry = Assert.Single(fileSystem.EnumerateEntries(root));

        fileSystem.DeleteEntry(root, entry);

        Assert.False(Directory.Exists(junction));
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public void EnumerateEntries_RemainsAnchoredAfterRootPathReplacement()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var sandbox = new TestDirectory();
        var trash = Path.Combine(sandbox.Path, "trash");
        var movedTrash = Path.Combine(sandbox.Path, "moved-trash");
        var outside = Path.Combine(sandbox.Path, "outside");
        Directory.CreateDirectory(trash);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(trash, "original.txt"), "remove");
        var sentinel = Path.Combine(outside, "sentinel.txt");
        File.WriteAllText(sentinel, "keep");
        var fileSystem = new WindowsTrashFileSystem();

        using var root = fileSystem.OpenRoot(trash);
        Directory.Move(trash, movedTrash);
        sandbox.CreateJunction(trash, outside);

        var entry = Assert.Single(fileSystem.EnumerateEntries(root));
        fileSystem.DeleteEntry(root, entry);

        Assert.True(File.Exists(sentinel));
        Assert.False(File.Exists(Path.Combine(movedTrash, "original.txt")));
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly List<string> junctions = [];

        public string Path { get; } = Directory.CreateTempSubdirectory("DiskClean.Tests-").FullName;

        public void CreateJunction(string junctionPath, string targetPath)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{targetPath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            if (!process.Start())
                throw new Xunit.Sdk.XunitException("Could not start cmd.exe to create a junction.");

            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new Xunit.Sdk.XunitException(
                    $"Could not create a test junction (exit {process.ExitCode}): {output}{error}");
            }

            junctions.Add(junctionPath);
        }

        public void Dispose()
        {
            foreach (string junction in junctions)
            {
                if (Directory.Exists(junction))
                    Directory.Delete(junction);
            }

            Directory.Delete(Path, recursive: true);
        }
    }
}
