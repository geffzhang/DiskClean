using System.Runtime.InteropServices;
using DiskClean.Models;

namespace DiskClean.Services;

internal interface IWindowsRecycleBinApi
{
    int EmptyAll(string? rootPath, uint flags);
}

internal sealed class WindowsRecycleBinApi : IWindowsRecycleBinApi
{
    public int EmptyAll(string? rootPath, uint flags) =>
        SHEmptyRecycleBinW(IntPtr.Zero, rootPath, flags);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? rootPath, uint flags);
}

internal sealed class WindowsTrashBackend(IWindowsRecycleBinApi api) : ITrashBackend
{
    internal const uint SherbNoConfirmation = 0x00000001;
    internal const uint SherbNoSound = 0x00000004;

    public bool SupportsCancellation => false;

    public Task<TrashCleanupReport> EmptyAsync(
        CancellationToken cancellationToken,
        IProgress<TrashCleanupProgress>? progress = null) =>
        Task.Run(() =>
        {
            var hresult = api.EmptyAll(
                rootPath: null,
                SherbNoConfirmation | SherbNoSound);
            var failures = hresult < 0
                ? new[]
                {
                    new TrashCleanupFailure(
                        "Windows 回收站（所有卷）",
                        $"SHEmptyRecycleBinW 返回 0x{hresult:X8}")
                }
                : Array.Empty<TrashCleanupFailure>();
            return new TrashCleanupReport(1, false, failures);
        });
}
