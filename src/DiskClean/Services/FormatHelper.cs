namespace DiskClean.Services;

public static class FormatHelper
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "-";
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes:N0} B"
            : $"{value:N2} {Units[unit]}";
    }

    public static string FormatDate(DateTime utc) =>
        utc == default ? "-" : utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public static string Shorten(string path, int max = 78) =>
        path.Length <= max ? path : "…" + path[^max..];
}
