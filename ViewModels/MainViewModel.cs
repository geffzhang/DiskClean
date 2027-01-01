using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.ViewModels;

public sealed class MainViewModel : ViewModelBase
{
    private readonly Dictionary<string, FileRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _trashCleanupCts;
    private bool _trashCleanupCanCancel;
    private ScanResult? _lastResult;

    private string _rootPath = PlatformInfo.HomeDirectory;
    private int _recentDays = 30;
    private int _parallelism;
    private int _duplicateMinKb = 4;
    private bool _findDuplicates = true;
    private bool _skipHiddenDirectories;
    // 默认不再额外复制一份备份：文件进回收站本身就是可还原副本，
    // 再备份一次会让磁盘同时存在两份等量数据（大文件场景下反而更占空间）。
    private bool _createBackup;
    private bool _permanentDelete;
    private bool _isBusy;
    private bool _isProgressIndeterminate = true;
    private double _progressPercent;
    private bool _hasResults;
    private string _statusText = "就绪 · 默认仅做只读分析，不会修改任何文件";
    private string _progressText = "尚未扫描";
    private int _selectedCount;
    private string _selectedSizeText = "0 B";
    private string _totalSizeText = "—";
    private string _fileCountText = "—";
    private string _directoryCountText = "—";
    private string _protectedText = "—";
    private string _duplicateWastedText = "—";
    private string _reclaimableText = "—";
    private string _errorCountText = "—";
    private string _elapsedText = "—";
    private string _lastReportPath = "";
    private string _backupUsageText = "统计中…";
    private string _cleanupResultSummary = "";
    private bool _hasCleanupResults;

    public MainViewModel()
    {
        BrowseFolderCommand = new AsyncRelayCommand(BrowseFolderAsync, () => !IsBusy);
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelCurrentOperation(),
            _ => IsBusy && (_cts is not null || (_trashCleanupCts is not null && _trashCleanupCanCancel)));
        ExportReportCommand = new AsyncRelayCommand(ExportReportAsync, () => !IsBusy && HasResults);
        ClearSelectionCommand = new RelayCommand(_ => ClearSelection(), _ => !IsBusy && CleanupList.Count > 0);
        EmptyTrashCommand = new AsyncRelayCommand(EmptyTrashAsync, () => !IsBusy);
        ExecuteCleanupCommand = new AsyncRelayCommand(ExecuteCleanupAsync,
            () => !IsBusy && CleanupList.Count > 0);
        OpenOutputCommand = new RelayCommand(_ => OpenOutput());
        OpenRecycleBinCommand = new RelayCommand(_ => OpenRecycleBin());
        OpenBackupCommand = new RelayCommand(_ => OpenBackup());

        Log("DiskClean 已启动 · .NET 10 / Avalonia 12 / AtomUI 6.2.12");
        Log("安全边界：桌面 / 文档 / 下载 / 图片、AppData、配置与凭据目录、系统文件、符号链接、近期活跃文件禁止清理");
        Log($"报告目录：{ReportsDirectory}");
        Log($"备份目录：{BackupDirectory}");
        Log($"并行扫描已启用：{ScanOptions.ResolveParallelism(0)} 线程（可在配置栏调整）");
        Log($"重要：清理默认移入{PlatformInfo.TrashShortName}，磁盘空间不会立即释放；" +
            $"需清空{PlatformInfo.TrashShortName}，并在确认无误后删除 backups/ 下的备份目录");
        Log($"如需立即释放空间，可勾选「直接删除（不进{PlatformInfo.TrashShortName}）」：文件不可恢复，确认时需输入「永久删除」");
        RefreshBackupUsage();
    }

    // ---------------------------------------------------------------- 配置

    public string RootPath { get => _rootPath; set => Set(ref _rootPath, value); }
    public int RecentDays { get => _recentDays; set => Set(ref _recentDays, Math.Max(1, value)); }
    /// <summary>并行度，0 = 自动。</summary>
    public int Parallelism { get => _parallelism; set => Set(ref _parallelism, Math.Clamp(value, 0, 32)); }
    public string ParallelismHint => $"0 = 自动（{ScanOptions.ResolveParallelism(0)} 线程）";
    /// <summary>重复检测的最小体积（KB）；0 表示不跳过任何文件（最慢）。</summary>
    public int DuplicateMinKb { get => _duplicateMinKb; set => Set(ref _duplicateMinKb, Math.Clamp(value, 0, 1024)); }

    // 编译绑定要求 string ← string，输入框用下面三个包装属性，避免 AOT 下隐式转换不可靠
    public string RecentDaysText
    {
        get => RecentDays.ToString();
        set
        {
            if (int.TryParse(value, out var parsed)) RecentDays = parsed;
            Raise(nameof(RecentDaysText));
        }
    }

    public string ParallelismText
    {
        get => Parallelism.ToString();
        set
        {
            if (int.TryParse(value, out var parsed)) Parallelism = parsed;
            Raise(nameof(ParallelismText));
        }
    }

    public string DuplicateMinKbText
    {
        get => DuplicateMinKb.ToString();
        set
        {
            if (int.TryParse(value, out var parsed)) DuplicateMinKb = parsed;
            Raise(nameof(DuplicateMinKbText));
        }
    }
    public bool FindDuplicates { get => _findDuplicates; set => Set(ref _findDuplicates, value); }
    public bool SkipHiddenDirectories { get => _skipHiddenDirectories; set => Set(ref _skipHiddenDirectories, value); }
    public bool CreateBackup { get => _createBackup; set => Set(ref _createBackup, value); }
    /// <summary>直接删除（不进回收站）。默认关闭，开启后需输入专用确认词。</summary>
    public bool PermanentDelete
    {
        get => _permanentDelete;
        set
        {
            if (Set(ref _permanentDelete, value)) Raise(nameof(ExecuteButtonText));
        }
    }
    public string ExecuteButtonText => PermanentDelete ? "执行永久删除" : "执行清理";
    public string TrashButtonText => PlatformInfo.TrashShortName;
    public string EmptyTrashButtonText => $"清空{PlatformInfo.TrashShortName}";
    public CleanupMode CurrentMode => PermanentDelete ? CleanupMode.Permanent : CleanupMode.RecycleBin;

    public static string WorkspaceRoot { get; } = ResolveWorkspaceRoot();
    public static string ReportsDirectory { get; } = Path.Combine(WorkspaceRoot, "reports");
    public static string BackupDirectory { get; } = Path.Combine(WorkspaceRoot, "backups");

    public string ProtectedRulesText =>
        "禁止清理：" + string.Join("、", PathGuard.ProtectedTopLevel.Take(18)) + " 等";

    // ---------------------------------------------------------------- 状态

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value)) RefreshCommands();
        }
    }

    public bool HasResults { get => _hasResults; private set { if (Set(ref _hasResults, value)) RefreshCommands(); } }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set => Set(ref _isProgressIndeterminate, value);
    }
    public double ProgressPercent
    {
        get => _progressPercent;
        private set => Set(ref _progressPercent, value);
    }
    public string TotalSizeText { get => _totalSizeText; private set => Set(ref _totalSizeText, value); }
    public string FileCountText { get => _fileCountText; private set => Set(ref _fileCountText, value); }
    public string DirectoryCountText { get => _directoryCountText; private set => Set(ref _directoryCountText, value); }
    public string ProtectedText { get => _protectedText; private set => Set(ref _protectedText, value); }
    public string DuplicateWastedText { get => _duplicateWastedText; private set => Set(ref _duplicateWastedText, value); }
    public string ReclaimableText { get => _reclaimableText; private set => Set(ref _reclaimableText, value); }
    public string ErrorCountText { get => _errorCountText; private set => Set(ref _errorCountText, value); }
    public string ElapsedText { get => _elapsedText; private set => Set(ref _elapsedText, value); }
    public string LastReportPath { get => _lastReportPath; private set => Set(ref _lastReportPath, value); }
    /// <summary>历史备份目录当前占用的磁盘空间，让用户看到「空间去哪了」。</summary>
    public string BackupUsageText { get => _backupUsageText; private set => Set(ref _backupUsageText, value); }
    public string CleanupResultSummary
    {
        get => _cleanupResultSummary;
        private set => Set(ref _cleanupResultSummary, value);
    }
    public bool HasCleanupResults
    {
        get => _hasCleanupResults;
        private set => Set(ref _hasCleanupResults, value);
    }
    public int SelectedCount { get => _selectedCount; private set => Set(ref _selectedCount, value); }
    public string SelectedSizeText { get => _selectedSizeText; private set => Set(ref _selectedSizeText, value); }
    public bool HasSelection => CleanupList.Count > 0;

    // ---------------------------------------------------------------- 集合

    // 声明为可替换：清理结束后整体换新实例并广播 PropertyChanged，
    // 即使 NativeAOT 下反射绑定没有订阅 INotifyCollectionChanged，也会重新取值。
    public ObservableCollection<DirStat> DirectoryStats { get; private set; } = new();
    public ObservableCollection<ExtStat> ExtensionStats { get; private set; } = new();
    public ObservableCollection<FileRow> LargeFiles { get; private set; } = new();
    public ObservableCollection<FileRow> CandidateFiles { get; private set; } = new();
    public ObservableCollection<FileRow> OldFiles { get; private set; } = new();
    public ObservableCollection<DuplicateGroupVm> DuplicateGroups { get; private set; } = new();
    public ObservableCollection<FileRow> CleanupList { get; private set; } = new();
    public ObservableCollection<string> Logs { get; private set; } = new();
    /// <summary>最近一次清理的逐文件执行结果，展示在「清理清单」页。</summary>
    public ObservableCollection<CleanupResultRow> CleanupResults { get; private set; } = new();

    /// <summary>清理完成且界面数据已重建时触发，窗口据此强制重新绑定并切到清单页。</summary>
    public event Action? ResultsRefreshed;

    /// <summary>用于确认运行的是哪一版程序（AOT 下 Assembly.Location 为空，必须用进程路径）。</summary>
    public string BuildStamp { get; } = ResolveBuildStamp();

    private static string ResolveBuildStamp()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return File.GetLastWriteTime(path).ToString("MM-dd HH:mm");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 构建标记只是诊断信息，取不到不能影响启动
        }
        return "—";
    }

    // ---------------------------------------------------------------- 命令

    public AsyncRelayCommand BrowseFolderCommand { get; }
    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand ExportReportCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public AsyncRelayCommand EmptyTrashCommand { get; }
    public AsyncRelayCommand ExecuteCleanupCommand { get; }
    public RelayCommand OpenOutputCommand { get; }
    public RelayCommand OpenRecycleBinCommand { get; }
    public RelayCommand OpenBackupCommand { get; }

    /// <summary>由窗口注入，负责弹出强制二次确认对话框。</summary>
    public Func<CleanupRequest, Task<bool>>? ConfirmCleanupAsync { get; set; }

    /// <summary>由窗口注入，负责弹出清空系统回收站的强制确认对话框。</summary>
    public Func<Task<bool>>? ConfirmTrashCleanupAsync { get; set; }

    /// <summary>由窗口注入，打开系统目录选择对话框并返回选中的本地路径。</summary>
    public Func<Task<string?>>? PickFolderAsync { get; set; }

    // ---------------------------------------------------------------- 目录选择

    private async Task BrowseFolderAsync()
    {
        if (PickFolderAsync is null) return;
        try
        {
            var picked = await PickFolderAsync().ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(picked)) return;      // 用户取消
            if (!Directory.Exists(picked))
            {
                Log("所选目录不存在：" + picked);
                return;
            }

            RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
            Log($"已选择扫描目录：{RootPath}");
            StatusText = "目录已选择，点击「开始扫描」开始只读分析";
        }
        catch (Exception ex)
        {
            Log("选择目录失败：" + ex.Message + "（可继续手工输入路径）");
        }
    }

    // ---------------------------------------------------------------- 扫描

    private async Task ScanAsync()
    {
        if (!Directory.Exists(RootPath))
        {
            StatusText = "目录不存在或无法访问：" + RootPath;
            Log(StatusText);
            return;
        }

        _cts = new CancellationTokenSource();
        IsBusy = true;
        ClearAllResults();
        StatusText = "正在只读扫描…";
        ProgressText = "枚举文件中";
        Log($"开始扫描 {RootPath}（只读，不修改任何文件）");

        var totalWatch = Stopwatch.StartNew();
        var progress = new Progress<ScanProgress>(p =>
        {
            ProgressText = $"已扫描 {p.DirectoryCount:N0} 个目录 / {p.FileCount:N0} 个文件 · {FormatHelper.FormatBytes(p.Bytes)}";
            StatusText = "正在扫描：" + FormatHelper.Shorten(p.CurrentPath, 62);
        });

        try
        {
            var options = new ScanOptions
            {
                SkipHiddenDirectories = SkipHiddenDirectories,
                RecentDaysProtection = RecentDays,
                FindDuplicates = FindDuplicates,
                MaxDegreeOfParallelism = Parallelism
            };

            var result = await new DiskScanner()
                .ScanAsync(RootPath, options, progress, _cts.Token)
                .ConfigureAwait(true);

            if (FindDuplicates)
            {
                Log($"重复检测范围：体积 ≥ {DuplicateMinKb} KB（0 = 全量检测，碎片文件多时会明显变慢）");
                StatusText = "正在检测重复文件（体积分组 → 并行指纹 → SHA256 校验）…";
                var dupProgress = new Progress<string>(s => StatusText = s);
                var groups = await Task.Run(
                    () => DuplicateFinder.Find(result.Files, options.MaxFullHashSize,
                        dupProgress, _cts.Token, Parallelism, (long)DuplicateMinKb * 1024),
                    _cts.Token).ConfigureAwait(true);
                result.Duplicates.AddRange(groups);
                result.DuplicateWastedBytes = groups.Sum(g => g.WastedBytes);
            }
            else
            {
                result.DuplicateWastedBytes = 0;
            }

            ApplyResult(result);
            ElapsedText = $"{totalWatch.Elapsed.TotalSeconds:F1} s";
            StatusText = $"扫描完成 · 总耗时 {totalWatch.Elapsed.TotalSeconds:F1}s · 只读分析，未删除任何文件";
            Log($"扫描完成：{result.Files.Count:N0} 个文件 / {FormatHelper.FormatBytes(result.TotalBytes)}，" +
                $"不可访问项 {result.ErrorCount}");
            Log($"枚举耗时 {result.Elapsed.TotalSeconds:F1}s（并行 {ScanOptions.ResolveParallelism(Parallelism)} 线程，" +
                $"{result.Files.Count / Math.Max(0.001, result.Elapsed.TotalSeconds):N0} 文件/秒），" +
                $"总耗时 {totalWatch.Elapsed.TotalSeconds:F1}s");
            Log($"受保护 {result.ProtectedCount:N0} 个文件；重复文件 {result.Duplicates.Count:N0} 组，" +
                $"理论可释放 {FormatHelper.FormatBytes(result.DuplicateWastedBytes)}");
        }
        catch (OperationCanceledException)
        {
            StatusText = "扫描已取消，未改动任何文件";
            ProgressText = "已取消";
            Log(StatusText);
        }
        catch (Exception ex)
        {
            StatusText = "扫描失败：" + ex.Message;
            Log(StatusText);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsBusy = false;
            RefreshCommands();
        }
    }

    private void ClearAllResults()
    {
        _lastResult = null;
        _rows.Clear();
        DirectoryStats.Clear();
        ExtensionStats.Clear();
        LargeFiles.Clear();
        CandidateFiles.Clear();
        OldFiles.Clear();
        DuplicateGroups.Clear();
        CleanupList.Clear();
        HasResults = false;
        RefreshSummarySelection();
    }

    /// <summary>
    /// 单次遍历完成全部视图构建：三个 Top-N 用最小堆（O(n log k)），
    /// 不再为几十万个文件逐个创建 FileRow，也不再做 4 次全量排序。
    /// </summary>
    private void ApplyResult(ScanResult r)
    {
        _lastResult = r;
        _rows.Clear();

        Replace(DirectoryStats, r.Directories);
        Replace(ExtensionStats, r.Extensions);

        var now = DateTime.UtcNow;
        var largeQueue = new PriorityQueue<FileEntry, long>();
        var candidateQueue = new PriorityQueue<FileEntry, long>();
        var oldQueue = new PriorityQueue<FileEntry, long>();
        long candidateBytes = 0;

        foreach (var f in r.Files)
        {
            Offer(largeQueue, f, 150);
            if (f.IsProtected) continue;
            if (f.Category.Length > 0)
            {
                candidateBytes += f.Size;
                Offer(candidateQueue, f, 250);
            }
            if ((now - f.LastWriteTimeUtc).TotalDays > 365)
                Offer(oldQueue, f, 150);
        }

        Replace(LargeFiles, Drain(largeQueue).Select(GetRow));
        Replace(CandidateFiles, Drain(candidateQueue).Select(GetRow));
        Replace(OldFiles, Drain(oldQueue).Select(GetRow));
        Replace(DuplicateGroups, r.Duplicates.Take(100)
            .Select(g => new DuplicateGroupVm(this, g, g.Files.Select(GetRow))));

        TotalSizeText = FormatHelper.FormatBytes(r.TotalBytes);
        FileCountText = r.Files.Count.ToString("N0");
        DirectoryCountText = r.DirectoryCount.ToString("N0");
        ProtectedText = $"{r.ProtectedCount:N0} 个 / {FormatHelper.FormatBytes(r.ProtectedBytes)}";
        DuplicateWastedText = FindDuplicates
            ? $"{FormatHelper.FormatBytes(r.DuplicateWastedBytes)}（{r.Duplicates.Count:N0} 组）"
            : "未检测";
        ErrorCountText = r.ErrorCount.ToString("N0");
        ElapsedText = $"{r.Elapsed.TotalSeconds:F1} s";
        ReclaimableText = FormatHelper.FormatBytes(r.DuplicateWastedBytes + candidateBytes);
        HasResults = true;
        ProgressText = "扫描完成";
    }

    private static void Offer(PriorityQueue<FileEntry, long> queue, FileEntry file, int capacity)
    {
        if (queue.Count < capacity)
        {
            queue.Enqueue(file, file.Size);
            return;
        }
        if (queue.TryPeek(out _, out long smallest) && file.Size > smallest)
            queue.DequeueEnqueue(file, file.Size);
    }

    private static List<FileEntry> Drain(PriorityQueue<FileEntry, long> queue)
    {
        var list = new List<FileEntry>(queue.Count);
        while (queue.TryDequeue(out var file, out _)) list.Add(file);
        list.Reverse();
        return list;
    }

    /// <summary>按需创建 UI 行对象并缓存，保证各页签勾选状态共享同一实例。</summary>
    private FileRow GetRow(FileEntry f)
    {
        if (_rows.TryGetValue(f.FullPath, out var row)) return row;
        row = new FileRow(this, f);
        _rows[f.FullPath] = row;
        return row;
    }

    // ---------------------------------------------------------------- 勾选

    public void NotifySelectionChanged(FileRow row, bool selected)
    {
        if (selected)
        {
            if (!CleanupList.Contains(row)) CleanupList.Add(row);
        }
        else
        {
            CleanupList.Remove(row);
        }
        RefreshSummarySelection();
    }

    private void RefreshSummarySelection()
    {
        SelectedCount = CleanupList.Count;
        SelectedSizeText = FormatHelper.FormatBytes(CleanupList.Sum(r => r.Size));
        Raise(nameof(HasSelection));
        RefreshCommands();
    }

    public void SelectDuplicateCopies(DuplicateGroupVm group)
    {
        if (!group.Group.IsVerified) return;
        int added = 0;
        foreach (var row in group.Rows.Skip(1))   // 始终保留组内第一个副本
        {
            if (row.CanSelect && !row.IsSelected)
            {
                row.IsSelected = true;
                added++;
            }
        }
        Log($"重复组 {group.HashText}：已将 {added} 个多余副本加入清单（保留 1 个）");
    }

    public void ClearSelection(bool writeLog = true)
    {
        foreach (var row in CleanupList.ToList())
            row.IsSelected = false;
        if (writeLog) Log("已清空清理清单（仅重置勾选，不影响磁盘文件）");
    }

    private List<CleanupTarget> BuildTargets() => CleanupList
        .Where(r => r.CanSelect)
        .Select(r => new CleanupTarget(r.FullPath, r.Size, r.Category))
        .ToList();

    // ---------------------------------------------------------------- 报告

    private async Task ExportReportAsync()
    {
        if (_lastResult is null)
        {
            Log("请先执行扫描再导出报告");
            return;
        }
        IsBusy = true;
        try
        {
            StatusText = "正在生成 CSV / HTML 报告…";
            var result = _lastResult;
            var targets = BuildTargets();
            var files = await Task.Run(() => ReportExporter.Export(result, targets, ReportsDirectory))
                .ConfigureAwait(true);
            LastReportPath = files.HtmlPath;
            Log("CSV 报告：" + files.CsvPath);
            Log("HTML 报告：" + files.HtmlPath);
            StatusText = "报告已导出到 " + ReportsDirectory;
        }
        catch (Exception ex)
        {
            StatusText = "导出失败：" + ex.Message;
            Log(StatusText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------------------------------------------------------- 清理

    private void CancelCurrentOperation()
    {
        _cts?.Cancel();
        if (_trashCleanupCanCancel)
            _trashCleanupCts?.Cancel();
    }

    private async Task EmptyTrashAsync()
    {
        Log("【命令】清空回收站按钮已触发");
        if (ConfirmTrashCleanupAsync is null)
        {
            StatusText = "无法清空回收站：确认窗口未配置";
            Log(StatusText);
            return;
        }

        StatusText = "等待确认清空回收站…";
        bool confirmed;
        try
        {
            confirmed = await ConfirmTrashCleanupAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusText = "清空回收站确认失败：" + ex.Message;
            Log(StatusText);
            return;
        }

        if (!confirmed)
        {
            StatusText = "已取消清空回收站，未改动任何内容";
            Log(StatusText);
            return;
        }

        bool progressSnapshotMismatch = false;
        try
        {
            var cleaner = new TrashCleaner();
            _trashCleanupCanCancel = cleaner.SupportsCancellation;
            _trashCleanupCts = _trashCleanupCanCancel ? new CancellationTokenSource() : null;
            IsBusy = true;
            StatusText = $"正在清空{PlatformInfo.TrashShortName}…";
            IsProgressIndeterminate = true;
            ProgressPercent = 0;
            ProgressText = "正在统计回收站条目…";
            Log(StatusText);

            var report = await cleaner.EmptyAsync(
                _trashCleanupCts?.Token ?? CancellationToken.None,
                new Progress<TrashCleanupProgress>(UpdateTrashCleanupProgress)).ConfigureAwait(true);
            progressSnapshotMismatch = report.ProgressSnapshotMismatch;

            if (report.Cancelled)
                StatusText = FormatTrashCancellationStatus(
                    PlatformInfo.TrashShortName,
                    report.DeletedEntryCount);
            else if (!report.HasLocations)
                StatusText = $"未找到当前用户可访问的标准{PlatformInfo.TrashShortName}位置";
            else if (report.Failures.Count == 0)
                StatusText = PlatformInfo.IsWindows
                    ? $"已清空当前用户在所有就绪卷上的{PlatformInfo.TrashShortName}"
                    : $"已清空{PlatformInfo.TrashShortName}（{report.LocationCount} 个位置）";
            else if (report.HasPartialSuccess)
                StatusText = $"清空{PlatformInfo.TrashShortName}部分完成：{report.Failures.Count} 项失败";
            else
                StatusText = $"清空{PlatformInfo.TrashShortName}失败：{report.Failures.Count} 项未能处理";

            Log(StatusText);
            if (progressSnapshotMismatch)
                Log("回收站条目在预统计与清理期间发生变化，进度百分比不可用");
            foreach (var failure in report.Failures.Take(20))
                Log($"清空失败：{failure.Location} · {failure.Reason}");
            int omitted = Math.Max(0, report.Failures.Count - 20);
            if (omitted > 0)
                Log($"另有 {omitted} 条清空失败记录未显示");
        }
        catch (OperationCanceledException)
        {
            StatusText = $"清空{PlatformInfo.TrashShortName}已取消，可能只完成了部分内容";
            Log(StatusText);
        }
        catch (Exception ex)
        {
            StatusText = $"清空{PlatformInfo.TrashShortName}失败：" + ex.Message;
            Log(StatusText);
        }
        finally
        {
            _trashCleanupCts?.Dispose();
            _trashCleanupCts = null;
            _trashCleanupCanCancel = false;
            IsProgressIndeterminate = true;
            ProgressText = progressSnapshotMismatch
                ? "统计快照已变化，进度百分比不可用"
                : "清理操作已结束";
            IsBusy = false;
            RefreshCommands();
        }
    }

    internal void UpdateTrashCleanupProgress(TrashCleanupProgress progress)
    {
        if (progress.Stage == TrashCleanupProgressStage.Counting)
        {
            IsProgressIndeterminate = true;
            ProgressPercent = 0;
            ProgressText = $"统计中：已扫描 {progress.ProcessedEntries:N0} 项";
            return;
        }

        if (progress.TotalEntries is not long total)
        {
            IsProgressIndeterminate = true;
            ProgressText = $"已处理 {progress.ProcessedEntries:N0} 项 · 总数不确定";
            return;
        }

        var percent = total == 0
            ? 100d
            : Math.Clamp(progress.ProcessedEntries * 100d / total, 0d, 100d);
        var eta = progress.EstimatedRemaining is { } remaining
            ? FormatEta(remaining)
            : "正在计算";
        IsProgressIndeterminate = false;
        ProgressPercent = percent;
        ProgressText =
            $"已处理 {progress.ProcessedEntries:N0}/{total:N0} 项 · {percent:F0}% · 预计剩余 {eta}";
    }

    private static string FormatEta(TimeSpan remaining)
    {
        long seconds = (long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        return $"{seconds / 3600:00}:{seconds % 3600 / 60:00}:{seconds % 60:00}";
    }

    internal static string FormatTrashCancellationStatus(string trashShortName, long deletedEntryCount) =>
        $"清空{trashShortName}已取消，已删除 {deletedEntryCount} 项";

    private async Task ExecuteCleanupAsync()
    {
        Log("【命令】执行清理按钮已触发");
        var targets = BuildTargets();
        Log($"【命令】构建清理目标 {targets.Count} 个");
        if (targets.Count == 0)
        {
            Log("【命令】清理清单为空，终止");
            return;
        }

        var sizeMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets) sizeMap[target.FullPath] = target.Size;

        var mode = CurrentMode;
        var request = new CleanupRequest(targets, mode, CreateBackup, BackupDirectory);
        StatusText = "等待二次确认…";
        Log($"已发起清理：{targets.Count} 个文件 · 模式=" +
            $"{(mode == CleanupMode.Permanent ? "直接删除" : PlatformInfo.TrashShortName)} · 等待二次确认");
        if (ConfirmCleanupAsync is not null)
        {
            bool confirmed = await ConfirmCleanupAsync(request).ConfigureAwait(true);
            Log($"【确认】对话框返回 {confirmed}");
            if (!confirmed)
            {
                StatusText = "二次确认未通过，未删除任何文件";
                Log(StatusText + "（确认词不匹配，或关闭了确认窗口）");
                CleanupResultSummary = StatusText + " · 请确认已输入正确的确认词";
                CleanupResults = new ObservableCollection<CleanupResultRow>();
                Raise(nameof(CleanupResults));
                HasCleanupResults = true;
                ResultsRefreshed?.Invoke();
                return;
            }
            Log("二次确认已通过，开始执行清理");
        }

        IsBusy = true;
        string modeText = mode == CleanupMode.Permanent
            ? $"直接删除（不进{PlatformInfo.TrashShortName}）"
            : $"移入{PlatformInfo.TrashShortName}";
        Log($"开始清理 {targets.Count} 个文件 · 每批 {CleanupService.MaxBatchSize} 个 · " +
            $"备份={CreateBackup} · 目标={modeText}");
        var progress = new Progress<CleanupProgress>(p =>
        {
            StatusText = p.Message;
            ProgressText = $"{p.Completed}/{p.Total} · {FormatHelper.Shorten(p.CurrentPath, 54)}";
        });

        try
        {
            var report = await new CleanupService().ExecuteAsync(
                targets, RootPath, BackupDirectory, CreateBackup, RecentDays, mode,
                progress, CancellationToken.None).ConfigureAwait(true);

            bool permanent = mode == CleanupMode.Permanent;
            if (permanent)
                Log($"已永久删除 {report.DeletedCount} 个文件 / " +
                    $"{FormatHelper.FormatBytes(report.DeletedBytes)}；不进回收站、无法从系统还原，磁盘空间已释放");
            else
                Log($"已从原位置移走 {report.DeletedCount} 个文件 / " +
                    $"{FormatHelper.FormatBytes(report.DeletedBytes)}；它们现在位于 {PlatformInfo.TrashName}，磁盘空间尚未释放");
            if (report.BackupCount > 0)
                Log($"额外备份副本 {report.BackupCount} 个 / " +
                    $"{FormatHelper.FormatBytes(report.BackupBytes)}，这部分会持续占用磁盘" +
                    (permanent ? "，删除备份目录后才完全释放" : ""));
            if (report.BackupDirectory is not null)
                Log("备份目录：" + report.BackupDirectory);
            if (permanent && !CreateBackup)
                Log("本次未创建备份：被删除的文件已不可恢复");
            if (report.Skipped.Count > 0 || report.Failed.Count > 0)
                Log($"跳过 {report.Skipped.Count} 个 / 失败 {report.Failed.Count} 个（详见下方记录）");
            foreach (var item in report.Skipped.Take(20))
                Log("跳过：" + item.Path + " · " + item.Reason);
            foreach (var item in report.Failed.Take(20))
                Log("失败：" + item.Path + " · " + item.Reason);
            int omitted = Math.Max(0, report.Skipped.Count - 20) + Math.Max(0, report.Failed.Count - 20);
            if (omitted > 0) Log($"另有 {omitted} 条跳过/失败记录未显示");
            Log(permanent
                ? report.BackupCount > 0
                    ? "要完全释放空间：确认无误后删除备份目录（点「备份目录」）"
                    : "磁盘空间已释放"
                : $"要真正释放空间：清空{PlatformInfo.TrashName}；若开启了备份，确认无误后再删除备份目录（点「备份目录」）");

            ShowCleanupResults(report, mode, sizeMap);
            ClearSelection(writeLog: false);
            RefreshAfterCleanup(report);
            RefreshBackupUsage();
            StatusText = permanent
                ? $"已永久删除 {report.DeletedCount} 个文件 · 界面已同步 · 磁盘空间已释放"
                : $"已移走 {report.DeletedCount} 个文件 · 界面已同步 · 清空{PlatformInfo.TrashShortName}后才释放磁盘空间";
        }
        catch (Exception ex)
        {
            StatusText = "清理中断：" + ex.Message;
            Log(StatusText);
            CleanupResultSummary = "清理中断：" + ex.Message;
            CleanupResults = new ObservableCollection<CleanupResultRow>();
            Raise(nameof(CleanupResults));
            HasCleanupResults = true;
        }
        finally
        {
            IsBusy = false;
            RefreshCommands();
            // 无论成功、部分失败还是异常，都让窗口切到清单页并强制重新绑定
            ResultsRefreshed?.Invoke();
        }
    }

    /// <summary>把清理报告逐条展开成清单页可见的执行结果。</summary>
    private void ShowCleanupResults(
        CleanupReport report,
        CleanupMode mode,
        IReadOnlyDictionary<string, long> sizeMap)
    {
        var rows = new List<CleanupResultRow>();
        string successStatus = mode == CleanupMode.Permanent
            ? "已永久删除"
            : $"已移入{PlatformInfo.TrashShortName}";

        foreach (var path in report.DeletedPaths)
        {
            sizeMap.TryGetValue(path, out var size);
            rows.Add(new CleanupResultRow(
                Path.GetFileName(path), path, FormatHelper.FormatBytes(size),
                successStatus, "完成", true));
        }
        foreach (var (path, reason) in report.Skipped)
            rows.Add(new CleanupResultRow(Path.GetFileName(path), path, "—", "已跳过", reason, false));
        foreach (var (path, reason) in report.Failed)
            rows.Add(new CleanupResultRow(Path.GetFileName(path), path, "—", "失败", reason, false));

        CleanupResults = new ObservableCollection<CleanupResultRow>(rows);
        Raise(nameof(CleanupResults));
        CleanupResultSummary =
            $"本次执行：成功 {report.DeletedCount} · 跳过 {report.Skipped.Count} · 失败 {report.Failed.Count}" +
            (mode == CleanupMode.Permanent
                ? " · 直接删除（不可恢复，空间已释放）"
                : $" · 文件在{PlatformInfo.TrashShortName}，清空后才释放空间");
        HasCleanupResults = true;
        Log("清理结果已写入清单页：" + CleanupResultSummary);
    }

    /// <summary>
    /// 清理成功后立即把已删除的文件从内存结果与所有视图中移除，并重算统计。
    /// 不重新扫描磁盘（毫秒级），避免清理后界面仍显示幽灵文件。
    /// </summary>
    private void RefreshAfterCleanup(CleanupReport report)
    {
        var r = _lastResult;
        if (r is null || report.DeletedPaths.Count == 0) return;

        var removed = new HashSet<string>(report.DeletedPaths, StringComparer.OrdinalIgnoreCase);
        r.Files.RemoveAll(f => removed.Contains(f.FullPath));

        // 重复组：过滤掉已删除成员，只剩 1 个副本的组不再成立
        var keptGroups = new List<DuplicateGroup>();
        foreach (var group in r.Duplicates)
        {
            var kept = group.Files.Where(f => !removed.Contains(f.FullPath)).ToList();
            if (kept.Count < 2) continue;
            keptGroups.Add(new DuplicateGroup
            {
                Hash = group.Hash,
                Size = group.Size,
                Files = kept,
                IsVerified = group.IsVerified
            });
        }
        r.Duplicates.Clear();
        r.Duplicates.AddRange(keptGroups);
        r.DuplicateWastedBytes = keptGroups.Sum(g => g.WastedBytes);

        RecomputeAggregates(r);
        ApplyResult(r);          // 重建 Top-N 列表、目录/类型分布与所有概览指标
        RebindCollections();     // 换集合实例 + 广播，绕过 AOT 下不订阅集合通知的问题

        ProgressText = "界面已同步";
        Log($"界面已同步：移除 {report.DeletedPaths.Count} 个已清理文件，" +
            $"剩余 {r.Files.Count:N0} 个文件 / {FormatHelper.FormatBytes(r.TotalBytes)}");
    }

    /// <summary>把所有列表集合替换为新实例并广播属性变更，强制 UI 重新取值。</summary>
    private void RebindCollections()
    {
        DirectoryStats = new ObservableCollection<DirStat>(DirectoryStats);
        ExtensionStats = new ObservableCollection<ExtStat>(ExtensionStats);
        LargeFiles = new ObservableCollection<FileRow>(LargeFiles);
        CandidateFiles = new ObservableCollection<FileRow>(CandidateFiles);
        OldFiles = new ObservableCollection<FileRow>(OldFiles);
        DuplicateGroups = new ObservableCollection<DuplicateGroupVm>(DuplicateGroups);
        CleanupList = new ObservableCollection<FileRow>(CleanupList);
        CleanupResults = new ObservableCollection<CleanupResultRow>(CleanupResults);
        Logs = new ObservableCollection<string>(Logs);

        Raise(nameof(DirectoryStats));
        Raise(nameof(ExtensionStats));
        Raise(nameof(LargeFiles));
        Raise(nameof(CandidateFiles));
        Raise(nameof(OldFiles));
        Raise(nameof(DuplicateGroups));
        Raise(nameof(CleanupList));
        Raise(nameof(CleanupResults));
        Raise(nameof(CleanupResultSummary));
        Raise(nameof(HasCleanupResults));
        Raise(nameof(Logs));
        Raise(nameof(HasSelection));
        Raise(nameof(SelectedCount));
        Raise(nameof(SelectedSizeText));
    }

    /// <summary>按扫描时同一口径，从剩余文件重算总量与目录/类型聚合。</summary>
    private static void RecomputeAggregates(ScanResult r)
    {
        const string rootDirect = "(根目录直接文件)";
        var root = r.RootPath;
        var dirAgg = new Dictionary<string, (long Bytes, long Count)>(StringComparer.OrdinalIgnoreCase);
        var extAgg = new Dictionary<string, (long Bytes, long Count)>(StringComparer.OrdinalIgnoreCase);
        long total = 0, protectedBytes = 0;
        int protectedCount = 0;

        static void Accumulate(Dictionary<string, (long Bytes, long Count)> map, string key, long size)
        {
            map.TryGetValue(key, out var current);
            map[key] = (current.Bytes + size, current.Count + 1);
        }

        foreach (var f in r.Files)
        {
            total += f.Size;
            if (f.IsProtected)
            {
                protectedCount++;
                protectedBytes += f.Size;
            }

            var relative = PathGuard.GetRelativePath(f.FullPath, root);
            var parts = relative.Split(PathGuard.Separators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2) Accumulate(dirAgg, Path.Combine(root, parts[0]), f.Size);
            if (parts.Length >= 3) Accumulate(dirAgg, Path.Combine(root, parts[0], parts[1]), f.Size);
            if (parts.Length == 1) Accumulate(dirAgg, rootDirect, f.Size);
            Accumulate(extAgg, f.Extension, f.Size);
        }

        r.TotalBytes = total;
        r.ProtectedBytes = protectedBytes;
        r.ProtectedCount = protectedCount;

        r.Directories.Clear();
        foreach (var kv in dirAgg.OrderByDescending(k => k.Value.Bytes).Take(150))
        {
            r.Directories.Add(new DirStat
            {
                FullPath = kv.Key,
                DisplayName = kv.Key == rootDirect ? rootDirect : PathGuard.GetRelativePath(kv.Key, root),
                Size = kv.Value.Bytes,
                FileCount = kv.Value.Count,
                Ratio = total > 0 ? (double)kv.Value.Bytes / total : 0
            });
        }

        r.Extensions.Clear();
        foreach (var kv in extAgg.OrderByDescending(k => k.Value.Bytes).Take(40))
        {
            r.Extensions.Add(new ExtStat
            {
                Extension = kv.Key,
                Size = kv.Value.Bytes,
                FileCount = kv.Value.Count,
                Ratio = total > 0 ? (double)kv.Value.Bytes / total : 0
            });
        }
    }

    // ---------------------------------------------------------------- 辅助

    public void Log(string message)
    {
        Logs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        while (Logs.Count > 200) Logs.RemoveAt(Logs.Count - 1);

        // 落盘，便于在无法自动化操作 UI 时定位「命令是否触发 / 确认是否通过」
        try
        {
            Directory.CreateDirectory(ReportsDirectory);
            File.AppendAllText(
                Path.Combine(ReportsDirectory, "diskclean.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 日志写入失败不能影响主流程
        }
    }

    private void RefreshCommands()
    {
        BrowseFolderCommand.RaiseCanExecuteChanged();
        ScanCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        ExportReportCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
        EmptyTrashCommand.RaiseCanExecuteChanged();
        ExecuteCleanupCommand.RaiseCanExecuteChanged();
    }

    private void RefreshBackupUsage()
    {
        try
        {
            if (!Directory.Exists(BackupDirectory))
            {
                BackupUsageText = "无备份";
                return;
            }

            long total = 0;
            int count = 0;
            foreach (var file in Directory.EnumerateFiles(BackupDirectory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                    count++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 单个文件读不到不影响整体统计
                }
            }
            BackupUsageText = count == 0
                ? "无备份"
                : $"{count:N0} 个 / {FormatHelper.FormatBytes(total)}（可释放）";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupUsageText = "无法统计";
        }
    }

    private void OpenOutput() => OpenFolder(ReportsDirectory, createIfMissing: true);

    private void OpenBackup() => OpenFolder(BackupDirectory);

    private void OpenRecycleBin()
    {
        var target = PlatformInfo.TrashOpenTarget;
        // Windows 用的是 shell: 命名空间，不是真实目录
        if (!PlatformInfo.IsWindows && !Directory.Exists(target))
        {
            Log(PlatformInfo.TrashName + "目录不存在：" + target);
            return;
        }
        LaunchShell(target, PlatformInfo.TrashShortName);
    }

    private void OpenFolder(string path, bool createIfMissing = false)
    {
        try
        {
            if (createIfMissing) Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log("创建目录失败：" + ex.Message);
            return;
        }

        if (!Directory.Exists(path))
        {
            Log("目录不存在：" + path);
            return;
        }
        LaunchShell(path, "目录");
    }

    private void LaunchShell(string target, string label)
    {
        try
        {
            Process.Start(new ProcessStartInfo(PlatformInfo.ShellOpenCommand, target)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log($"打开{label}失败：" + ex.Message);
        }
    }

    private static string ResolveWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DiskClean.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "WorkBuddy", "DiskClean");
    }
}
