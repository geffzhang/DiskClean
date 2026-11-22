using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using DiskClean.Models;

namespace DiskClean.Services;

/// <summary>
/// 重复文件检测。优化要点：
/// 1) 按体积一次遍历分组，避免 GroupBy + Count() 的多次枚举；
/// 2) 小文件（≤256KB）一次读全量 SHA256，直接当作最终哈希，消除原来的「读两遍」；
/// 3) 中/大文件先并行做首尾 64KB 快速指纹，只有同指纹的桶才并行做全量校验；
/// 4) 所有文件 I/O 并行执行，进度按 200ms 节流。
/// </summary>
public static class DuplicateFinder
{
    private const int ChunkSize = 64 * 1024;
    private const int SmallFileThreshold = 256 * 1024;

    public static List<DuplicateGroup> Find(
        IReadOnlyList<FileEntry> files,
        long maxFullHashSize,
        IProgress<string>? progress,
        CancellationToken ct,
        int configuredParallelism = 0,
        long minSize = 4096)
    {
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = ScanOptions.ResolveParallelism(configuredParallelism),
            CancellationToken = ct
        };

        // --- 阶段 0：按体积分组（单次遍历） ---
        var bySize = new Dictionary<long, List<FileEntry>>();
        int skippedSmall = 0;
        foreach (var file in files)
        {
            if (file.Size <= 0) continue;
            if (file.Size < minSize) { skippedSmall++; continue; }
            if (!bySize.TryGetValue(file.Size, out var list))
                bySize[file.Size] = list = new List<FileEntry>();
            list.Add(file);
        }
        if (skippedSmall > 0)
            progress?.Report($"已跳过 {skippedSmall:N0} 个小于 {FormatHelper.FormatBytes(minSize)} 的文件（可在配置栏调为 0 全量检测）…");

        var candidates = new List<Candidate>();
        foreach (var kv in bySize)
        {
            if (kv.Value.Count < 2) continue;
            foreach (var file in kv.Value)
                candidates.Add(new Candidate { File = file });
        }

        if (candidates.Count == 0) return new List<DuplicateGroup>();

        // --- 阶段 1：并行计算初始指纹 ---
        int completed = 0;
        long lastReport = Environment.TickCount64 - 1000;
        void Tick(int total)
        {
            int done = Interlocked.Increment(ref completed);
            long tick = Environment.TickCount64;
            if (tick - lastReport >= 200)
            {
                lastReport = tick;
                progress?.Report($"重复检测 {done:N0}/{total:N0} 个候选…");
            }
        }

        Parallel.ForEach(candidates, parallelOptions, candidate =>
        {
            if (ct.IsCancellationRequested) return;
            var (hash, isFull) = ComputeInitialFingerprint(candidate.File, maxFullHashSize);
            candidate.Fingerprint = hash;
            candidate.IsFullHash = isFull;
            Tick(candidates.Count);
        });
        ct.ThrowIfCancellationRequested();

        // --- 阶段 2：按 (体积, 初始指纹) 分桶 ---
        var buckets = new Dictionary<(long Size, string Hash), List<Candidate>>();
        foreach (var candidate in candidates)
        {
            if (candidate.Fingerprint is null) continue;
            var key = (candidate.File.Size, candidate.Fingerprint);
            if (!buckets.TryGetValue(key, out var bucket))
                buckets[key] = bucket = new List<Candidate>();
            bucket.Add(candidate);
        }

        var multi = buckets.Values.Where(b => b.Count > 1).ToList();

        // --- 阶段 3：只对中等体积、且已有同指纹伙伴的文件做全量校验 ---
        var needFull = multi.SelectMany(b => b)
            .Where(c => !c.IsFullHash &&
                        c.File.Size > SmallFileThreshold &&
                        c.File.Size <= maxFullHashSize)
            .ToList();

        Parallel.ForEach(needFull, parallelOptions, candidate =>
        {
            if (ct.IsCancellationRequested) return;
            candidate.VerifiedHash = FullHash(candidate.File.FullPath);
        });
        ct.ThrowIfCancellationRequested();

        // --- 阶段 4：按最终哈希输出重复组 ---
        var groups = new List<DuplicateGroup>();
        foreach (var bucket in multi)
        {
            long size = bucket[0].File.Size;
            bool tooLarge = size > maxFullHashSize;
            var byFinalHash = new Dictionary<string, List<FileEntry>>(StringComparer.Ordinal);

            foreach (var candidate in bucket)
            {
                string? finalHash = candidate.IsFullHash || tooLarge
                    ? candidate.Fingerprint
                    : candidate.VerifiedHash;
                if (finalHash is null) continue;

                if (!byFinalHash.TryGetValue(finalHash, out var same))
                    byFinalHash[finalHash] = same = new List<FileEntry>();
                same.Add(candidate.File);
            }

            foreach (var kv in byFinalHash.Where(pair => pair.Value.Count > 1))
            {
                groups.Add(new DuplicateGroup
                {
                    Hash = kv.Key,
                    Size = size,
                    Files = kv.Value.OrderBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList(),
                    IsVerified = !tooLarge
                });
            }
        }

        return groups.OrderByDescending(g => g.WastedBytes).ToList();
    }

    private sealed class Candidate
    {
        public required FileEntry File { get; init; }
        public string? Fingerprint { get; set; }
        public bool IsFullHash { get; set; }
        public string? VerifiedHash { get; set; }
    }

    private static (string? Hash, bool IsFull) ComputeInitialFingerprint(FileEntry file, long maxFullHashSize)
    {
        try
        {
            using var fs = Open(file.FullPath);
            if (file.Size <= SmallFileThreshold)
                return (Convert.ToHexString(SHA256.HashData(fs)), true);
            return (QuickFingerprint(fs, file.Size), false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return (null, false);
        }
    }

    private static string QuickFingerprint(FileStream fs, long size)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int head = ReadUpTo(fs, buffer, ChunkSize);
            hash.AppendData(buffer.AsSpan(0, head));

            if (size > ChunkSize * 2)
            {
                fs.Seek(-ChunkSize, SeekOrigin.End);
                int tail = ReadUpTo(fs, buffer, ChunkSize);
                hash.AppendData(buffer.AsSpan(0, tail));
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int ReadUpTo(FileStream fs, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = fs.Read(buffer, total, count - total);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    private static string? FullHash(string path)
    {
        try
        {
            using var fs = Open(path);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static FileStream Open(string path) => new(
        path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete,
        ChunkSize, FileOptions.SequentialScan);
}
