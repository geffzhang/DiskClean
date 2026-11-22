using System.IO;

namespace DiskClean.Services;

/// <summary>
/// 硬安全边界。任何进入清理流程的文件都必须再次通过这里。
/// 设计原则：桌面 / 文档 / 下载 / 图片等个人目录、系统与应用配置目录、
/// 符号链接、系统文件、最近修改过的活跃文件，一律禁止清理（但仍完整参与分析统计）。
/// </summary>
public static class PathGuard
{
    /// <summary>用户主目录下的个人数据目录与配置目录，整体禁止清理。</summary>
    public static readonly IReadOnlyList<string> ProtectedTopLevel = new[]
    {
        "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music",
        "OneDrive", "Favorites", "Contacts", "Links", "Searches",
        "Saved Games", "3D Objects", "AppData", "Application Data",
        "Cookies", "Local Settings", "NetHood", "PrintHood", "Recent",
        "SendTo", "Start Menu", "Templates",
        ".workbuddy", ".ssh", ".gnupg", ".aws", ".azure", ".kube",
        ".config", ".git", ".svn", ".hg", ".vscode", ".idea",
        "$RECYCLE.BIN", "System Volume Information",
        "NTUSER.DAT", "ntuser.dat.LOG1", "ntuser.ini",
        // macOS 个人数据与系统目录（~/Library 与 Windows AppData 同理，整体保护）
        "Library", "Applications", "Movies", "Public", "Sites",
        ".Trash", ".Trashes", "System", "Volumes", "private", "usr"
    };

    /// <summary>可再生目录：允许突破"最近修改"保护，但仍受个人目录黑名单约束。</summary>
    private static readonly HashSet<string> RegenerableDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "__pycache__", ".pytest_cache", ".mypy_cache",
        ".gradle", "target", "dist", "build", "out", "TestResults", "artifacts",
        "packages", ".nuget", "bower_components", ".venv", "venv", "site-packages",
        "Cache", "cache", "Caches", "Temp", "temp", "tmp", "CrashDumps", "logs", "Logs"
    };

    private static readonly HashSet<string> ProtectedSet =
        new(ProtectedTopLevel, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> TempExtensionSet =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".tmp", ".temp", ".log", ".bak", ".old", ".dmp", ".crdownload",
            ".part", ".etl", ".cache", ".chk", ".gid", ".fts"
        };

    private static readonly HashSet<string> TempFileNames = new(StringComparer.OrdinalIgnoreCase)
    { "Thumbs.db", ".DS_Store", "desktop.ini", "ehthumbs.db", "errorlog.txt" };

    internal static readonly char[] Separators = { '\\', '/' };

    /// <summary>
    /// 扫描「绝对路径」的每一段是否命中保护名单。
    /// 只看相对 root 的段会漏掉「把受保护目录本身设为扫描根」的情况，
    /// 例如 root = C:\Users\me\Documents\Cnblogs 时相对路径只剩文件名，
    /// Documents 会被绕过，个人文档就成了「可清理」。零分配（命中时才分配）。
    /// </summary>
    private static string? FindProtectedSegmentInFullPath(string fullPath)
    {
        var lookup = ProtectedSet.GetAlternateLookup<ReadOnlySpan<char>>();
        var span = fullPath.AsSpan();
        int start = 0;
        for (int i = 0; i <= span.Length; i++)
        {
            if (i != span.Length && span[i] != '\\' && span[i] != '/') continue;
            if (i > start)
            {
                var segment = span[start..i];
                if (lookup.Contains(segment)) return segment.ToString();
            }
            start = i + 1;
        }
        return null;
    }

    // ------------------------------------------------------------------ 扫描热路径（按目录缓存）

    /// <summary>
    /// 目录级判定：黑名单与"可再生"属性对该目录下所有文件一致，
    /// 扫描时每个目录只算一次，避免逐文件重复解析整条路径。
    /// </summary>
    public static (string? Protection, bool Regenerable) EvaluateDirectory(string dirFullPath, string rootPath)
    {
        var absoluteHit = FindProtectedSegmentInFullPath(dirFullPath);
        if (absoluteHit is not null)
            return ($"受保护目录 {absoluteHit}", false);

        var relative = GetRelativePath(dirFullPath, rootPath);
        if (relative == "." || relative.Length == 0)
            return (null, false);

        var parts = relative.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (ProtectedSet.Contains(part))
                return ($"受保护目录 {part}", false);
        }

        return (null, parts.Any(RegenerableDirs.Contains));
    }

    /// <summary>文件名本身命中保护名单（如 NTUSER.DAT）。零分配。</summary>
    public static bool IsProtectedFileName(ReadOnlySpan<char> fileName) =>
        ProtectedSet.GetAlternateLookup<ReadOnlySpan<char>>().Contains(fileName);

    /// <summary>临时文件 / 日志扩展名识别。零分配。</summary>
    public static bool IsTemporary(ReadOnlySpan<char> fileName, ReadOnlySpan<char> extension)
    {
        if (fileName.StartsWith("~$", StringComparison.Ordinal)) return true;
        if (TempFileNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(fileName)) return true;
        return !extension.IsEmpty &&
               TempExtensionSet.GetAlternateLookup<ReadOnlySpan<char>>().Contains(extension);
    }

    // ------------------------------------------------------------------ 清理阶段二次校验（低频）

    public static string? Evaluate(
        string fullPath,
        string rootPath,
        FileAttributes attributes,
        DateTime lastWriteTimeUtc,
        int recentDays)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return "符号链接 / 重解析点";

        if ((attributes & FileAttributes.System) != 0)
            return "系统文件";

        var absoluteHit = FindProtectedSegmentInFullPath(fullPath);
        if (absoluteHit is not null)
            return $"受保护目录 {absoluteHit}";

        var relative = GetRelativePath(fullPath, rootPath);
        var parts = relative.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
            return "根目录";

        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (ProtectedSet.Contains(parts[i]))
                return $"受保护目录 {parts[i]}";
        }

        if (ProtectedSet.Contains(parts[^1]))
            return "个人配置 / 系统文件";

        bool regenerable = parts.Take(parts.Length - 1).Any(RegenerableDirs.Contains);
        if (!regenerable && (DateTime.UtcNow - lastWriteTimeUtc).TotalDays < recentDays)
            return $"最近 {recentDays} 天内修改（活跃文件）";

        return null;
    }

    public static string GetRelativePath(string fullPath, string rootPath)
    {
        try
        {
            var rel = Path.GetRelativePath(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath)),
                Path.GetFullPath(fullPath));
            return rel.StartsWith("..") ? Path.GetFileName(fullPath) : rel;
        }
        catch
        {
            return Path.GetFileName(fullPath);
        }
    }

    /// <summary>自动候选类别识别（保留供报告等场景使用）。</summary>
    public static string? Classify(string fullPath, FileAttributes attributes, DateTime lastWriteUtc)
    {
        var name = Path.GetFileName(fullPath);
        var ext = Path.GetExtension(fullPath);
        var relative = fullPath.Replace('/', '\\');
        var parts = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Take(Math.Max(0, parts.Length - 1)).Any(RegenerableDirs.Contains))
            return "构建/缓存产物（可再生）";

        if (TempFileNames.Contains(name) || TempExtensionSet.Contains(ext) || name.StartsWith("~$"))
            return "临时 / 日志文件";

        if ((DateTime.UtcNow - lastWriteUtc).TotalDays > 365)
            return "超过 1 年未修改";

        return null;
    }
}
