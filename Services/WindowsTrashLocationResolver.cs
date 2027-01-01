using System.Globalization;
using System.Security.Principal;

namespace DiskClean.Services;

internal static class WindowsTrashLocationResolver
{
    internal static IReadOnlyList<string> Resolve(
        string userSid,
        IEnumerable<string> volumeRoots)
    {
        if (string.IsNullOrWhiteSpace(userSid) || !IsSidText(userSid))
            throw new ArgumentException("A valid Windows SID is required.", nameof(userSid));

        ArgumentNullException.ThrowIfNull(volumeRoots);

        return volumeRoots
            .Select(root => Path.Combine(root, "$Recycle.Bin", userSid))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static IReadOnlyList<string> ResolveCurrentUserLocations()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();

        string sid = WindowsIdentity.GetCurrent().User?.Value
            ?? throw new InvalidOperationException("The current Windows user SID is unavailable.");
        var roots = DriveInfo.GetDrives()
            .Where(drive => drive.IsReady)
            .Select(drive => drive.RootDirectory.FullName);
        return Resolve(sid, roots);
    }

    private static bool IsSidText(string value)
    {
        var segments = value.Split('-');
        return segments.Length >= 3
            && segments[0].Equals("S", StringComparison.OrdinalIgnoreCase)
            && segments.Skip(1).All(segment =>
                uint.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }
}
