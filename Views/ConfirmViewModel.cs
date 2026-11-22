using DiskClean.Models;
using DiskClean.Services;
using DiskClean.ViewModels;

namespace DiskClean.Views;

public sealed class ConfirmViewModel : ViewModelBase
{
    private string _confirmText = "";

    public ConfirmViewModel(CleanupRequest request)
    {
        Targets = request.Targets;
        IsPermanent = request.Mode == CleanupMode.Permanent;
        TotalSizeText = FormatHelper.FormatBytes(Targets.Sum(t => t.Size));
        BatchText = $"共 {Targets.Count} 个文件，分 {Math.Ceiling(Targets.Count / 10.0):0} 批处理，每批最多 10 个，逐批校验";

        BackupText = request.CreateBackup
            ? "将先完整备份到：" + request.BackupDirectory + "\\backup_时间戳\\（保持原目录结构），并逐个校验备份长度"
            : IsPermanent
                ? "未启用备份：文件将被永久删除，删除后完全无法恢复"
                : "未启用额外备份（文件仍可从回收站还原）";

        WarningTitle = IsPermanent
            ? "此操作非常危险，可能导致不可逆的数据丢失！"
            : "请逐项核对清理清单";
        var trash = PlatformInfo.TrashShortName;
        WarningDetail = IsPermanent
            ? $"文件会被直接删除，不会进入{trash}，无法从系统还原。请确认这些文件确实不再需要，或已另有备份。"
            : $"应用不会永久删除文件：先按要求处理备份，再把文件移入{trash}；但请务必确认清单中没有你需要的文件。";

        SpaceWarningText = IsPermanent
            ? request.CreateBackup
                ? $"磁盘空间提示：删除后立即释放 {TotalSizeText}，但备份仍占用 {TotalSizeText}；删除备份目录后才完全释放。"
                : $"磁盘空间提示：删除后立即释放 {TotalSizeText}；文件不可恢复。"
            : request.CreateBackup
                ? $"磁盘空间提示：文件移入{trash}后仍占用 {TotalSizeText}，额外备份会再占 {TotalSizeText}。" +
                  $"本次操作不会增加可用空间，需清空{trash}并删除备份目录。"
                : $"磁盘空间提示：文件移入{trash}后仍占用 {TotalSizeText}；只有清空{trash}才会真正释放空间。";

        ConfirmButtonText = IsPermanent ? "永久删除（不可恢复）" : $"执行清理（备份 → {trash}）";
        InputHint = $"请输入「{RequiredWord}」以解锁执行按钮";
    }

    public bool IsPermanent { get; }
    public string WarningTitle { get; }
    public string WarningDetail { get; }
    public string ConfirmButtonText { get; }
    public string InputHint { get; }
    public string SpaceWarningText { get; }

    public IReadOnlyList<CleanupTarget> Targets { get; }
    public string TotalSizeText { get; }
    public string BackupText { get; }
    public string BatchText { get; }
    public string SummaryText =>
        $"即将{(IsPermanent ? "永久删除" : "清理")} {Targets.Count} 个文件，合计 {TotalSizeText}";

    /// <summary>永久删除使用专用确认词，避免误用回收站模式的输入通过确认。</summary>
    public string RequiredWord => IsPermanent ? "永久删除" : "确认清理";

    public string ConfirmText
    {
        get => _confirmText;
        set
        {
            if (Set(ref _confirmText, value))
            {
                Raise(nameof(CanConfirm));
                Raise(nameof(ConfirmStatusText));
            }
        }
    }

    /// <summary>实时说明为什么按钮还没解锁，避免用户卡在确认词上却看不到原因。</summary>
    public string ConfirmStatusText => CanConfirm
        ? "确认词正确，执行按钮已解锁"
        : string.IsNullOrWhiteSpace(_confirmText)
            ? $"执行按钮已锁定：请输入「{RequiredWord}」"
            : $"输入不匹配（当前：{_confirmText}），请输入「{RequiredWord}」";

    public bool CanConfirm => _confirmText.Trim() == RequiredWord;
}
