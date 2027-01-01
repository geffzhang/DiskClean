using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using DiskClean.Models;

namespace DiskClean.Services;

/// <summary>
/// 严格只读的文件系统扫描器。性能要点：
/// 1) 按目录层级并行枚举（Parallel.ForEach + 每层同步），把 5 万次目录枚举摊到多个核上；
/// 2) 保护规则 / 类别 / 目录聚合键按「目录」缓存一次，逐文件不再解析整条路径；
/// 3) 线程本地聚合，层末单次合并，无锁争用；
/// 4) 进度按时间节流到 200ms，避免 UI 线程被回调淹没。
/// </summary>
public sealed class DiskScanner
{
    private const string RootDirectKey = "(根目录直接文件)";
    private const string BuildCategory = "构建/缓存产物（可再生）";
    private const string TempCategory = "临时 / 日志文件";
    private const string OldCategory = "超过 1 年未修改";

    private static readonly EnumerationOptions EnumOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public Task<ScanResult> ScanAsync(
        string rootPath,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
        => Task.Run(() => ScanCore(rootPath, options, progress, cancellationToken), cancellationToken);

    private static ScanResult ScanCore(
        string rootPath,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"目录不存在或无法访问：{root}");

        var result = new ScanResult { RootPath = root };
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = ScanOptions.ResolveParallelism(options.MaxDegreeOfParallelism),
            CancellationToken = ct
        };

        var now = DateTime.UtcNow;
        string recentReason = $"最近 {options.RecentDaysProtection} 天内修改（活跃文件）";
        double recentDays = options.RecentDaysProtection;

        var allFiles = new List<FileEntry>(16_384);
        var dirAgg = new Dictionary<string, (long Bytes, long Count)>(StringComparer.OrdinalIgnoreCase);
        var extAgg = new Dictionary<string, (long Bytes, long Count)>(StringComparer.OrdinalIgnoreCase);

        long totalBytes = 0, protectedBytes = 0;
        int dirCount = 0, errorCount = 0, protectedCount = 0;
        long lastReport = Environment.TickCount64 - 1000;

        var level = new List<string> { root };
        while (level.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var nextLevel = new ConcurrentBag<string>();
            var layerBatches = new ConcurrentBag<LayerBatch>();

            try
            {
                Parallel.ForEach(level, parallelOptions,
                    () => new LayerBatch(),
                (dir, loopState, batch) =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        loopState.Stop();
                        return batch;
                    }

                    batch.DirCount++;
                    var ctx = PrepareDirectory(dir, root);
                    try
                    {
                        foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", EnumOptions))
                        {
                            if (ct.IsCancellationRequested) break;
                            try
                            {
                                if (info is DirectoryInfo subDir)
                                {
                                    if (options.SkipHiddenDirectories &&
                                        (subDir.Attributes & FileAttributes.Hidden) != 0)
                                        continue;
                                    nextLevel.Add(subDir.FullName);
                                    continue;
                                }

                                if (info is FileInfo file)
                                    AddFile(file, batch, ctx, recentReason, recentDays, now);
                            }
                            catch (Exception ex) when (IsIoFailure(ex))
                            {
                                batch.ErrorCount++;
                            }
                        }
                    }
                    catch (Exception ex) when (IsIoFailure(ex))
                    {
                        batch.ErrorCount++;
                    }
                    return batch;
                },
                    layerBatches.Add);
            }
            catch (AggregateException) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }

            ct.ThrowIfCancellationRequested();

            foreach (var batch in layerBatches)
            {
                allFiles.AddRange(batch.Files);
                Merge(dirAgg, batch.DirAgg);
                Merge(extAgg, batch.ExtAgg);
                totalBytes += batch.TotalBytes;
                protectedBytes += batch.ProtectedBytes;
                protectedCount += batch.ProtectedCount;
                errorCount += batch.ErrorCount;
                dirCount += batch.DirCount;
            }

            level = nextLevel.ToList();
            long tick = Environment.TickCount64;
            if (tick - lastReport >= 200 || level.Count == 0)
            {
                lastReport = tick;
                progress?.Report(new ScanProgress(dirCount, allFiles.Count, totalBytes,
                    level.Count > 0 ? level[0] : root));
            }
        }

        result.Files.AddRange(allFiles);
        result.TotalBytes = totalBytes;
        result.DirectoryCount = dirCount;
        result.ErrorCount = errorCount;
        result.ProtectedBytes = protectedBytes;
        result.ProtectedCount = protectedCount;

        foreach (var kv in dirAgg.OrderByDescending(k => k.Value.Bytes).Take(150))
        {
            result.Directories.Add(new DirStat
            {
                FullPath = kv.Key,
                DisplayName = kv.Key == RootDirectKey
                    ? RootDirectKey
                    : PathGuard.GetRelativePath(kv.Key, root),
                Size = kv.Value.Bytes,
                FileCount = kv.Value.Count,
                Ratio = totalBytes > 0 ? (double)kv.Value.Bytes / totalBytes : 0
            });
        }

        foreach (var kv in extAgg.OrderByDescending(k => k.Value.Bytes).Take(40))
        {
            result.Extensions.Add(new ExtStat
            {
                Extension = kv.Key,
                Size = kv.Value.Bytes,
                FileCount = kv.Value.Count,
                Ratio = totalBytes > 0 ? (double)kv.Value.Bytes / totalBytes : 0
            });
        }

        result.Elapsed = sw.Elapsed;
        return result;
    }

    private readonly record struct DirContext(
        string? Key1,
        string? Key2,
        string? Protection,
        bool Regenerable);

    /// <summary>每个目录只算一次：聚合键 + 保护原因 + 是否可再生。</summary>
    private static DirContext PrepareDirectory(string dir, string root)
    {
        var verdict = PathGuard.EvaluateDirectory(dir, root);
        var relative = PathGuard.GetRelativePath(dir, root);
        var parts = relative.Split(PathGuard.Separators, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0 || relative == ".")
            return new DirContext(RootDirectKey, null, verdict.Protection, verdict.Regenerable);

        string key1 = Path.Combine(root, parts[0]);
        string? key2 = parts.Length >= 2
            ? Path.Combine(root, parts[0], parts[1])
            : null;
        return new DirContext(key1, key2, verdict.Protection, verdict.Regenerable);
    }

    private static void AddFile(
        FileInfo file,
        LayerBatch batch,
        DirContext ctx,
        string recentReason,
        double recentDays,
        DateTime now)
    {
        string fullPath = file.FullName;
        long size = file.Length;
        var lastWrite = file.LastWriteTimeUtc;
        var attrs = file.Attributes;

        // 用 span 切出文件名与扩展名，避免 Path.GetFileName / GetExtension 的重复分配
        var span = fullPath.AsSpan();
        int lastSep = span.LastIndexOfAny('\\', '/');
        var name = lastSep >= 0 ? span[(lastSep + 1)..] : span;
        int dot = name.LastIndexOf('.');
        var extSpan = dot > 0 ? name[dot..] : default;
        string extension = batch.GetExtension(extSpan);

        double ageDays = (now - lastWrite).TotalDays;

        string? protection = null;
        if ((attrs & FileAttributes.ReparsePoint) != 0) protection = "符号链接 / 重解析点";
        else if ((attrs & FileAttributes.System) != 0) protection = "系统文件";
        else if (ctx.Protection is not null) protection = ctx.Protection;
        else if (PathGuard.IsProtectedFileName(name)) protection = "个人配置 / 系统文件";
        else if (!ctx.Regenerable && ageDays < recentDays) protection = recentReason;

        string category = ctx.Regenerable ? BuildCategory
            : PathGuard.IsTemporary(name, extSpan) ? TempCategory
            : ageDays > 365 ? OldCategory
            : "";

        batch.Files.Add(new FileEntry(fullPath, size, lastWrite, extension, attrs)
        {
            ProtectionReason = protection,
            Category = category
        });
        batch.TotalBytes += size;
        if (protection is not null)
        {
            batch.ProtectedCount++;
            batch.ProtectedBytes += size;
        }

        if (ctx.Key1 is not null) Accumulate(batch.DirAgg, ctx.Key1, size);
        if (ctx.Key2 is not null) Accumulate(batch.DirAgg, ctx.Key2, size);
        Accumulate(batch.ExtAgg, extension, size);
    }

    private sealed class LayerBatch
    {
        public readonly List<FileEntry> Files = new();
        public readonly Dictionary<string, (long Bytes, long Count)> DirAgg =
            new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, (long Bytes, long Count)> ExtAgg =
            new(StringComparer.OrdinalIgnoreCase);
        public long TotalBytes;
        public long ProtectedBytes;
        public int ProtectedCount;
        public int ErrorCount;
        public int DirCount;

        private readonly Dictionary<string, string> _extCache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>同一个扩展名只分配一次字符串，后续全部复用引用。</summary>
        public string GetExtension(ReadOnlySpan<char> extSpan)
        {
            if (extSpan.IsEmpty) return "(无扩展名)";
            var lookup = _extCache.GetAlternateLookup<ReadOnlySpan<char>>();
            if (lookup.TryGetValue(extSpan, out var cached)) return cached;
            string normalized = extSpan.ToString().ToLowerInvariant();
            _extCache[normalized] = normalized;
            return normalized;
        }
    }

    private static void Accumulate(Dictionary<string, (long Bytes, long Count)> map, string key, long size)
    {
        map.TryGetValue(key, out var current);
        map[key] = (current.Bytes + size, current.Count + 1);
    }

    private static void Merge(
        Dictionary<string, (long Bytes, long Count)> target,
        Dictionary<string, (long Bytes, long Count)> source)
    {
        foreach (var kv in source)
        {
            target.TryGetValue(kv.Key, out var current);
            target[kv.Key] = (current.Bytes + kv.Value.Bytes, current.Count + kv.Value.Count);
        }
    }

    private static bool IsIoFailure(Exception ex) => ex is
        UnauthorizedAccessException or IOException or System.Security.SecurityException
        or ArgumentException or NotSupportedException;
}
