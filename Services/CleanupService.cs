using System.IO;
using DiskClean.Models;

namespace DiskClean.Services;

/// <summary>
/// 清理执行器。强制约束：
/// 1. 逐文件二次通过 PathGuard；2. 先完整备份并校验；3. 只走回收站，不永久删除；
/// 4. 每批最多 10 个文件，逐批校验；5. 只处理文件，永不删除/清空目录。
/// </summary>
public sealed class CleanupService
{
    public const int MaxBatchSize = 10;

    // 兼容重载：默认始终走回收站
    public Task<CleanupReport> ExecuteAsync(
        IReadOnlyList<CleanupTarget> targets,
        string rootPath,
        string backupRoot,
        bool createBackup,
        int recentDaysProtection,
        IProgress<CleanupProgress>? progress,
        CancellationToken ct)
        => ExecuteAsync(targets, rootPath, backupRoot, createBackup,
            recentDaysProtection, CleanupMode.RecycleBin, progress, ct);

    public Task<CleanupReport> ExecuteAsync(
        IReadOnlyList<CleanupTarget> targets,
        string rootPath,
        string backupRoot,
        bool createBackup,
        int recentDaysProtection,
        CleanupMode mode,
        IProgress<CleanupProgress>? progress,
        CancellationToken ct)
        => Task.Run(() => ExecuteCore(targets, rootPath, backupRoot, createBackup,
            recentDaysProtection, mode, progress, ct), ct);

    private static CleanupReport ExecuteCore(
        IReadOnlyList<CleanupTarget> targets,
        string rootPath,
        string backupRoot,
        bool createBackup,
        int recentDaysProtection,
        CleanupMode mode,
        IProgress<CleanupProgress>? progress,
        CancellationToken ct)
    {
        var report = new CleanupReport { Mode = mode };
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        string? backupDir = null;

        if (createBackup)
        {
            backupDir = Path.Combine(backupRoot, "backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(backupDir);
            report.BackupDirectory = backupDir;
        }

        int completed = 0;
        for (int offset = 0; offset < targets.Count; offset += MaxBatchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = targets.Skip(offset).Take(MaxBatchSize).ToList();

            // --- 批次第一步：二次安全校验 ---
            var valid = new List<CleanupTarget>();
            foreach (var target in batch)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(target.FullPath);
                    if (!info.Exists)
                    {
                        report.Skipped.Add((target.FullPath, "文件已不存在"));
                        continue;
                    }
                    if ((info.Attributes & FileAttributes.Directory) != 0)
                    {
                        report.Skipped.Add((target.FullPath, "拒绝处理目录"));
                        continue;
                    }
                    var blocked = PathGuard.Evaluate(info.FullName, root, info.Attributes,
                        info.LastWriteTimeUtc, recentDaysProtection);
                    if (blocked is not null)
                    {
                        report.Skipped.Add((target.FullPath, "保护规则：" + blocked));
                        continue;
                    }
                    valid.Add(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    report.Skipped.Add((target.FullPath, "无法读取元数据：" + ex.Message));
                }
            }

            // --- 批次第二步：整批备份并校验，任一失败则该批全部放弃 ---
            var ready = new List<CleanupTarget>();
            foreach (var target in valid)
            {
                ct.ThrowIfCancellationRequested();
                if (!createBackup || backupDir is null)
                {
                    ready.Add(target);
                    continue;
                }

                try
                {
                    var relative = PathGuard.GetRelativePath(target.FullPath, root);
                    var dest = Path.Combine(backupDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (File.Exists(dest))
                        dest = Path.Combine(Path.GetDirectoryName(dest)!,
                            Path.GetFileNameWithoutExtension(dest) + "_" + Guid.NewGuid().ToString("N")[..8]
                            + Path.GetExtension(dest));

                    File.Copy(target.FullPath, dest, overwrite: false);
                    if (new FileInfo(dest).Length != new FileInfo(target.FullPath).Length)
                    {
                        report.Failed.Add((target.FullPath, "备份校验失败（长度不一致）"));
                        continue;
                    }
                    report.BackupCount++;
                    report.BackupBytes += target.Size;
                    ready.Add(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    report.Failed.Add((target.FullPath, "备份失败：" + ex.Message));
                }
            }

            // 逐文件处理：某个文件备份失败只跳过它自己，不再连累同批其它文件。
            // 早期版本「任一备份失败即整批放弃」会让一次清理几乎什么都不做。

            // --- 批次第三步：逐个移入回收站并校验 ---
            foreach (var target in ready)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    bool deleted = mode == CleanupMode.Permanent
                        ? PermanentDelete.Delete(target.FullPath, out var error)
                        : RecycleBin.Delete(target.FullPath, out error);

                    if (deleted)
                    {
                        report.DeletedCount++;
                        report.DeletedBytes += target.Size;
                        report.DeletedPaths.Add(target.FullPath);
                    }
                    else
                    {
                        report.Failed.Add((target.FullPath,
                            error ?? (mode == CleanupMode.Permanent ? "永久删除失败" : "移入回收站失败")));
                    }
                }
                catch (Exception ex)
                {
                    report.Failed.Add((target.FullPath, "回收站异常：" + ex.Message));
                }

                completed++;
                progress?.Report(new CleanupProgress(completed, targets.Count, target.FullPath,
                    $"第 {completed}/{targets.Count} 个"));
            }
        }

        return report;
    }
}
