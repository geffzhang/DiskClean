using DiskClean.Services;

namespace DiskClean.Tests.Services;

public sealed class WindowsTrashBackendTests
{
    [Fact]
    public async Task EmptyAsync_UsesShellForEveryVolumeWithoutPromptOrSound()
    {
        var api = new RecordingRecycleBinApi(result: 0);
        var backend = new WindowsTrashBackend(api);

        var report = await backend.EmptyAsync(CancellationToken.None);

        Assert.True(report.Succeeded);
        Assert.False(backend.SupportsCancellation);
        Assert.Equal(1, api.Calls);
        Assert.Null(api.RootPath);
        Assert.Equal(
            WindowsTrashBackend.SherbNoConfirmation | WindowsTrashBackend.SherbNoSound,
            api.Flags);
    }

    [Fact]
    public async Task EmptyAsync_ReportsShellFailure()
    {
        var api = new RecordingRecycleBinApi(unchecked((int)0x80070005));
        var backend = new WindowsTrashBackend(api);

        var report = await backend.EmptyAsync(CancellationToken.None);

        Assert.False(report.Succeeded);
        Assert.True(report.FailedCompletely);
        Assert.Contains("0x80070005", Assert.Single(report.Failures).Reason);
    }

    private sealed class RecordingRecycleBinApi(int result) : IWindowsRecycleBinApi
    {
        public int Calls { get; private set; }
        public string? RootPath { get; private set; }
        public uint Flags { get; private set; }

        public int EmptyAll(string? rootPath, uint flags)
        {
            Calls++;
            RootPath = rootPath;
            Flags = flags;
            return result;
        }
    }
}
