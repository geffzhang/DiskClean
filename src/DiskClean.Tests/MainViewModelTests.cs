using DiskClean.Models;
using DiskClean.ViewModels;

namespace DiskClean.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public void UpdateTrashCleanupProgress_ShowsCountingWithoutPercentage()
    {
        var viewModel = new MainViewModel();

        viewModel.UpdateTrashCleanupProgress(
            new TrashCleanupProgress(TrashCleanupProgressStage.Counting, 1234, null, null));

        Assert.True(viewModel.IsProgressIndeterminate);
        Assert.Equal(0d, viewModel.ProgressPercent);
        Assert.Contains(1234.ToString("N0"), viewModel.ProgressText);
    }

    [Fact]
    public void UpdateTrashCleanupProgress_ShowsDeletePercentageAndEta()
    {
        var viewModel = new MainViewModel();

        viewModel.UpdateTrashCleanupProgress(
            new TrashCleanupProgress(
                TrashCleanupProgressStage.Deleting, 25, 100, TimeSpan.FromMinutes(2)));

        Assert.False(viewModel.IsProgressIndeterminate);
        Assert.Equal(25d, viewModel.ProgressPercent);
        Assert.Contains("25%", viewModel.ProgressText);
        Assert.Contains("00:02:00", viewModel.ProgressText);
    }

    [Fact]
    public void UpdateTrashCleanupProgress_UsesIndeterminateBarWhenTotalIsUnknown()
    {
        var viewModel = new MainViewModel();

        viewModel.UpdateTrashCleanupProgress(
            new TrashCleanupProgress(TrashCleanupProgressStage.Deleting, 25, null, null));

        Assert.True(viewModel.IsProgressIndeterminate);
        Assert.Contains("25", viewModel.ProgressText);
        Assert.DoesNotContain("%", viewModel.ProgressText);
    }

    [Fact]
    public void UpdateTrashCleanupProgress_FormatsEtaBeyondOneDay()
    {
        var viewModel = new MainViewModel();

        viewModel.UpdateTrashCleanupProgress(
            new TrashCleanupProgress(
                TrashCleanupProgressStage.Deleting, 0, 100, TimeSpan.FromHours(26) + TimeSpan.FromSeconds(1)));

        Assert.Contains("26:00:01", viewModel.ProgressText);
    }

    [Fact]
    public void FormatTrashCancellationStatusIncludesDeletedEntryCount()
    {
        var status = MainViewModel.FormatTrashCancellationStatus("回收站", 12);

        Assert.Equal("清空回收站已取消，已删除 12 项", status);
    }

    [Fact]
    public void WorkspaceRoot_ResolvesRepositoryRootAfterProjectsMoveUnderSrc()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "DiskClean.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        Assert.Equal(directory.FullName, MainViewModel.WorkspaceRoot);
    }
}
