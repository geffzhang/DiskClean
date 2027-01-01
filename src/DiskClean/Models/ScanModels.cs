using System.IO;

namespace DiskClean.Models;

/// <summary>扫描到的单个文件（只读快照，绝不在扫描阶段修改磁盘）。</summary>
public sealed record FileEntry(
    string FullPath,
    long Size,
    DateTime LastWriteTimeUtc,
    string Extension,
    FileAttributes Attributes)
{
    /// <summary>非空表示该文件被保护规则拦截，禁止纳入清理。</summary>
    public string? ProtectionReason { get; init; }

    /// <summary>自动识别出的候选类别（构建产物 / 临时文件 / 重复副本 / 陈旧大文件）。</summary>
    public string Category { get; init; } = "";

    public bool IsProtected => ProtectionReason is not null;
}

public sealed class DirStat
{
    public required string FullPath { get; init; }
    public required string DisplayName { get; init; }
    public long Size { get; set; }
    public long FileCount { get; set; }
    public double Ratio { get; set; }
    public double RatioPercent => Math.Round(Ratio * 100, 1);
    public string SizeText => FormatSize(Size);
    public string FileCountText => FileCount.ToString("N0");

    internal static string FormatSize(long b) => Services.FormatHelper.FormatBytes(b);
}

public sealed class ExtStat
{
    public required string Extension { get; init; }
    public long Size { get; set; }
    public long FileCount { get; set; }
    public double Ratio { get; set; }
    public double RatioPercent => Math.Round(Ratio * 100, 1);
    public string SizeText => Services.FormatHelper.FormatBytes(Size);
    public string FileCountText => FileCount.ToString("N0");
}

public sealed class DuplicateGroup
{
    public required string Hash { get; init; }
    public long Size { get; init; }
    public required List<FileEntry> Files { get; init; }
    public bool IsVerified { get; init; } = true;
    public long WastedBytes => Size * Math.Max(0, Files.Count - 1);
    public string WastedText => Services.FormatHelper.FormatBytes(WastedBytes);
    public string SizeText => Services.FormatHelper.FormatBytes(Size);
}

public sealed class ScanResult
{
    public required string RootPath { get; init; }
    public List<FileEntry> Files { get; } = new();
    public List<DirStat> Directories { get; } = new();
    public List<ExtStat> Extensions { get; } = new();
    public List<DuplicateGroup> Duplicates { get; } = new();
    public long TotalBytes { get; set; }
    public int DirectoryCount { get; set; }
    public int ErrorCount { get; set; }
    public long ProtectedBytes { get; set; }
    public int ProtectedCount { get; set; }
    public long DuplicateWastedBytes { get; set; }
    public TimeSpan Elapsed { get; set; }
}

public sealed record ScanProgress(int DirectoryCount, long FileCount, long Bytes, string CurrentPath);

public sealed class ScanOptions
{
    public bool SkipHiddenDirectories { get; init; }
    public int RecentDaysProtection { get; init; } = 30;
    public bool FindDuplicates { get; init; } = true;
    /// <summary>超过该体积的文件只做快速指纹，不做全量哈希，避免分析阶段读爆磁盘。</summary>
    public long MaxFullHashSize { get; init; } = 512L * 1024 * 1024;

    /// <summary>参与重复检测的最小文件体积（字节）。小于该值的文件清理收益远低于 I/O 成本。</summary>
    public long DuplicateMinSize { get; init; } = 4096;

    /// <summary>并行度上限；0 表示自动（I/O 密集型，取 4~16 之间）。</summary>
    public int MaxDegreeOfParallelism { get; init; }

    public static int ResolveParallelism(int configured) =>
        configured > 0 ? Math.Clamp(configured, 1, 32) : Math.Clamp(Environment.ProcessorCount, 4, 16);
}

/// <summary>清理结果的去向。</summary>
public enum CleanupMode
{
    /// <summary>移入回收站（默认，可还原，不立即释放空间）。</summary>
    RecycleBin,
    /// <summary>直接删除（不进回收站，不可还原，立即释放空间）。</summary>
    Permanent
}

/// <summary>提交给清理服务的单个目标。</summary>
public sealed record CleanupTarget(string FullPath, long Size, string Reason);

/// <summary>交给最终确认对话框的请求，包含模式与备份设置。</summary>
public sealed record CleanupRequest(
    IReadOnlyList<CleanupTarget> Targets,
    CleanupMode Mode,
    bool CreateBackup,
    string BackupDirectory);

public sealed record CleanupProgress(int Completed, int Total, string CurrentPath, string Message);

/// <summary>清理清单页展示的单条执行结果。</summary>
public sealed record CleanupResultRow(
    string FileName,
    string FullPath,
    string SizeText,
    string Status,
    string Detail,
    bool Succeeded);

public sealed class CleanupReport
{
    public CleanupMode Mode { get; set; } = CleanupMode.RecycleBin;
    public int DeletedCount { get; set; }
    public long DeletedBytes { get; set; }
    public string? BackupDirectory { get; set; }
    /// <summary>额外创建的备份副本数量与体积（这部分会真正占用磁盘）。</summary>
    public int BackupCount { get; set; }
    public long BackupBytes { get; set; }
    /// <summary>成功移入回收站的路径，供 UI 在清理后同步移除对应行。</summary>
    public List<string> DeletedPaths { get; } = new();
    public List<(string Path, string Reason)> Skipped { get; } = new();
    public List<(string Path, string Reason)> Failed { get; } = new();
}
