using DiskClean.ViewModels;

namespace DiskClean.Views;

public sealed class ConfirmTrashCleanupViewModel : ViewModelBase
{
    private string _confirmText = "";

    public ConfirmTrashCleanupViewModel(bool isWindows)
    {
        WarningText = isWindows
            ? "将清空此 Windows 用户在所有磁盘卷中的回收站。已清空的文件不可恢复。"
            : "将清空当前用户在主目录及当前可访问挂载卷中的废纸篓。已清空的文件不可恢复。";
    }

    public string WarningText { get; }
    public string RequiredWord => "清空回收站";
    public string ConfirmButtonText => "清空回收站（不可恢复）";
    public string InputHint => $"请输入「{RequiredWord}」以解锁执行按钮";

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

    public bool CanConfirm => _confirmText.Trim() == RequiredWord;

    public string ConfirmStatusText => CanConfirm
        ? "确认词正确，执行按钮已解锁"
        : string.IsNullOrWhiteSpace(_confirmText)
            ? $"执行按钮已锁定：请输入「{RequiredWord}」"
            : $"输入不匹配（当前：{_confirmText}），请输入「{RequiredWord}」";
}
