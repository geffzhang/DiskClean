using DiskClean.Views;

namespace DiskClean.Tests.Views;

public sealed class ConfirmTrashCleanupViewModelTests
{
    [Fact]
    public void ConfirmationRequiresExactPhrase()
    {
        var viewModel = new ConfirmTrashCleanupViewModel(isWindows: true);

        Assert.False(viewModel.CanConfirm);
        viewModel.ConfirmText = "清空";
        Assert.False(viewModel.CanConfirm);
        viewModel.ConfirmText = "清空回收站 ";
        Assert.True(viewModel.CanConfirm);
        Assert.Equal("清空回收站", viewModel.RequiredWord);
    }

    [Fact]
    public void WindowsWarningNamesAllVolumesAndIrreversibility()
    {
        var viewModel = new ConfirmTrashCleanupViewModel(isWindows: true);

        Assert.Contains("所有磁盘卷", viewModel.WarningText);
        Assert.Contains("不可恢复", viewModel.WarningText);
    }

    [Fact]
    public void UnixWarningNamesCurrentUserTrashScope()
    {
        var viewModel = new ConfirmTrashCleanupViewModel(isWindows: false);

        Assert.Contains("当前用户", viewModel.WarningText);
        Assert.Contains("挂载卷", viewModel.WarningText);
        Assert.Contains("不可恢复", viewModel.WarningText);
    }
}
