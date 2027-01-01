using DiskClean.Models;

namespace DiskClean.Tests.Services;

public sealed class DirectoryTrashBackendTests
{
    [Fact]
    public void ReportWithFailuresIsNotSuccessful()
    {
        var report = new TrashCleanupReport(
            1,
            false,
            [new TrashCleanupFailure("trash-root", "access denied")]);

        Assert.False(report.Succeeded);
        Assert.True(report.HasLocations);
    }
}
