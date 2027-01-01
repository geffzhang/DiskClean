using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class TrashLocationResolverTests
{
    [Fact]
    public void ResolveMacIncludesOnlyTheCurrentUserTrashRoots()
    {
        var tempRoot = Path.GetTempPath();
        var roots = TrashLocationResolver.ResolveUnix(
            isMac: true,
            homeDirectory: Path.Combine(tempRoot, "home", "test"),
            xdgDataHome: null,
            userId: 501,
            mountedRoots:
            [
                Path.Combine(tempRoot, "volume-d"),
                Path.Combine(tempRoot, "volume-e")
            ]);

        Assert.Contains(Path.Combine(tempRoot, "home", "test", ".Trash"), roots);
        Assert.Contains(Path.Combine(tempRoot, "volume-d", ".Trashes", "501"), roots);
        Assert.Contains(Path.Combine(tempRoot, "volume-e", ".Trashes", "501"), roots);
        Assert.DoesNotContain(roots, path => path.Contains("502", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolveLinuxUsesXdgHomeAndCurrentUserVolumeTrash()
    {
        var roots = TrashLocationResolver.ResolveUnix(
            isMac: false,
            homeDirectory: "/home/test",
            xdgDataHome: "/data/test",
            userId: 1000,
            mountedRoots: ["/mnt/disk"]);

        Assert.Contains(Path.Combine("/data/test", "Trash"), roots);
        Assert.Contains(Path.Combine("/mnt/disk", ".Trash", "1000"), roots);
        Assert.Contains(Path.Combine("/mnt/disk", ".Trash-1000"), roots);
    }

    [Fact]
    public void ResolveLinuxFallsBackWhenXdgDataHomeIsRelative()
    {
        const string relativeDataHome = "relative/data";
        var home = Path.Combine(Path.GetTempPath(), "diskclean-home");

        var roots = TrashLocationResolver.ResolveUnix(
            isMac: false,
            homeDirectory: home,
            xdgDataHome: relativeDataHome,
            userId: 1000,
            mountedRoots: []);

        Assert.Contains(Path.Combine(home, ".local", "share", "Trash"), roots);
        Assert.DoesNotContain(Path.Combine(relativeDataHome, "Trash"), roots);
    }
}
