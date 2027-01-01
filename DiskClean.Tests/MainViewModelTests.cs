using DiskClean.ViewModels;

namespace DiskClean.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public void FormatTrashCancellationStatusIncludesDeletedEntryCount()
    {
        var status = MainViewModel.FormatTrashCancellationStatus("回收站", 12);

        Assert.Equal("清空回收站已取消，已删除 12 项", status);
    }
}
