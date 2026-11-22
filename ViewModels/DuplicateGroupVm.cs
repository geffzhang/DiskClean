using System.Collections.ObjectModel;
using System.Windows.Input;
using DiskClean.Models;
using DiskClean.Services;

namespace DiskClean.ViewModels;

public sealed class DuplicateGroupVm : ViewModelBase
{
    private readonly MainViewModel _owner;
    private bool _isExpanded;

    public DuplicateGroupVm(MainViewModel owner, DuplicateGroup group, IEnumerable<FileRow> rows)
    {
        _owner = owner;
        Group = group;
        Rows = new ObservableCollection<FileRow>(rows);
        ExpandCommand = new RelayCommand(_ => IsExpanded = !IsExpanded);
        SelectCopiesCommand = new RelayCommand(_ => _owner.SelectDuplicateCopies(this),
            _ => Group.IsVerified);
    }

    public DuplicateGroup Group { get; }
    public ObservableCollection<FileRow> Rows { get; }
    public string SizeText => FormatHelper.FormatBytes(Group.Size);
    public string WastedText => FormatHelper.FormatBytes(Group.WastedBytes);
    public string CountText => Group.Files.Count.ToString("N0") + " 个副本";
    public string VerificationText => Group.IsVerified ? "SHA256 全量校验" : "疑似（未做全量校验）";
    public string FirstFileName => Rows.Count > 0 ? Rows[0].FileName : "";
    public string HashText => Group.Hash.Length > 16 ? Group.Hash[..16] + "…" : Group.Hash;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }

    public ICommand ExpandCommand { get; }
    public ICommand SelectCopiesCommand { get; }
}
