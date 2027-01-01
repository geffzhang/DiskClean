using System.Globalization;
using System.Runtime.InteropServices;

namespace DiskClean.Services;

internal static class TrashLocationResolver
{
    internal static IReadOnlyList<string> ResolveUnix(
        bool isMac,
        string homeDirectory,
        string? xdgDataHome,
        uint userId,
        IEnumerable<string> mountedRoots)
    {
        var roots = new List<string>();
        var uid = userId.ToString(CultureInfo.InvariantCulture);

        if (isMac)
        {
            roots.Add(Path.Combine(homeDirectory, ".Trash"));
            foreach (var mountRoot in mountedRoots)
                roots.Add(Path.Combine(mountRoot, ".Trashes", uid));
        }
        else
        {
            var dataHome = !string.IsNullOrWhiteSpace(xdgDataHome)
                && xdgDataHome.StartsWith("/", StringComparison.Ordinal)
                    ? xdgDataHome
                    : Path.Combine(homeDirectory, ".local", "share");
            roots.Add(Path.Combine(dataHome, "Trash"));

            foreach (var mountRoot in mountedRoots)
            {
                roots.Add(Path.Combine(mountRoot, ".Trash", uid));
                roots.Add(Path.Combine(mountRoot, $".Trash-{uid}"));
            }
        }

        return roots
            .Select(Path.TrimEndingDirectorySeparator)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static IReadOnlyList<string> ResolveCurrentUserLocations()
    {
        if (!PlatformInfo.IsMac && !PlatformInfo.IsLinux)
            throw new PlatformNotSupportedException("Unix trash locations are available only on macOS and Linux.");

        var mountedRoots = DriveInfo.GetDrives()
            .Where(drive => drive.IsReady)
            .Select(drive => drive.RootDirectory.FullName)
            .ToArray();

        return ResolveUnix(
            PlatformInfo.IsMac,
            PlatformInfo.HomeDirectory,
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            GetEffectiveUserId(),
            mountedRoots);
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
