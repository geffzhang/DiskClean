using System.IO;
using System.Windows.Input;
using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.ViewModels;

/// <summary>
/// 一个文件在 UI 中的唯一行对象。大文件 / 旧文件 / 重复文件 / 清理清单
/// 全部复用同一实例，勾选状态天然同步。
/// </summary>
public sealed class FileRow : ViewModelBase
{
    private readonly MainViewModel _owner;
    private bool _isSelected;

    public FileRow(MainViewModel owner, FileEntry entry)
    {
        _owner = owner;
        Entry = entry;
        ToggleCommand = new RelayCommand(_ => IsSelected = !IsSelected, _ => CanSelect);
        AddCommand = new RelayCommand(_ => IsSelected = true, _ => CanSelect && !IsSelected);
    }

    public FileEntry Entry { get; }
    public string FullPath => Entry.FullPath;
    public string FileName => Path.GetFileName(Entry.FullPath);
    public string DirectoryName => Path.GetDirectoryName(Entry.FullPath) ?? "";
    public long Size => Entry.Size;
    public string SizeText => FormatHelper.FormatBytes(Entry.Size);
    public string ModifiedText => FormatHelper.FormatDate(Entry.LastWriteTimeUtc);
    public string Extension => Entry.Extension;
    public string Category => string.IsNullOrEmpty(Entry.Category) ? "手动选择" : Entry.Category;
    public string ProtectionReason => Entry.ProtectionReason ?? "";
    public bool CanSelect => !Entry.IsProtected;
    public string StatusText => CanSelect ? "可清理" : "受保护：" + ProtectionReason;
    public string RiskText => Category.Contains("构建") || Category.Contains("临时") ? "低" :
        Category.Contains("重复") ? "中" : "需确认";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!CanSelect) return;                 // 保护规则不可被 UI 绕过
            if (Set(ref _isSelected, value))
            {
                _owner.NotifySelectionChanged(this, value);
                Raise(nameof(StatusText));
                Raise(nameof(AddCommand));
            }
        }
    }

    public ICommand ToggleCommand { get; }
    public ICommand AddCommand { get; }

    /// <summary>清理成功后由 ViewModel 静默取消勾选，不触发集合回写。</summary>
    public void ResetSelectionSilently()
    {
        _isSelected = false;
        Raise(nameof(IsSelected));
    }
}
