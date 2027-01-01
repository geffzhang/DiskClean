using System.Runtime.InteropServices;

namespace DiskClean.Services;

/// <summary>
/// 把文件移入平台回收站：
/// Windows 走 Shell「删除到回收站」API；macOS 移入 ~/.Trash；Linux 移入 XDG Trash 目录。
/// 永久删除由 PermanentDelete 单独实现，这里始终是可恢复路径。
/// 注意：移入回收站/废纸篓不会释放磁盘空间，需要用户清空后才释放。
/// </summary>
internal static class RecycleBin
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW",
        CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation(ref ShFileOpStruct lpFileOp);

    public static bool Delete(string path) => Delete(path, out _);

    public static bool Delete(string path, out string? error) =>
        PlatformInfo.IsWindows
            ? DeleteWindows(path, out error)
            : DeleteToTrashFolder(path, PlatformInfo.TrashDirectory, out error);

    private static bool DeleteWindows(string path, out string? error)
    {
        var op = new ShFileOpStruct
        {
            hwnd = IntPtr.Zero,
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            pTo = string.Empty,
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            fAnyOperationsAborted = 0,
            hNameMappings = IntPtr.Zero,
            lpszProgressTitle = string.Empty
        };

        int rc = SHFileOperation(ref op);
        if (rc != 0)
        {
            error = $"SHFileOperation 返回 0x{rc:X8}（常见原因：文件被占用、只读、路径过长或回收站不可用）";
            return false;
        }
        if (op.fAnyOperationsAborted != 0)
        {
            error = "系统取消了本次回收站操作";
            return false;
        }
        if (File.Exists(path))
        {
            error = "系统报告成功但文件仍在原位置";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>trash 显式传入，便于在非 macOS 主机上验证同一段逻辑。</summary>
    internal static bool DeleteToTrashFolder(string path, string trash, out string? error)
    {
        try
        {
            Directory.CreateDirectory(trash);

            var name = Path.GetFileName(path);
            var dest = Path.Combine(trash, name);
            if (File.Exists(dest))
                dest = Path.Combine(trash,
                    Path.GetFileNameWithoutExtension(name) + "_" +
                    Guid.NewGuid().ToString("N")[..8] + Path.GetExtension(name));

            try
            {
                File.Move(path, dest);
            }
            catch (IOException)
            {
                // 跨卷时 rename 会失败：先复制进废纸篓，再删除原件，保证仍有可恢复副本
                File.Copy(path, dest, overwrite: false);
                File.Delete(path);
            }

            try
            {
                File.WriteAllText(dest + ".diskclean-origin", path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 元数据写不进去不影响回收
            }

            if (File.Exists(path))
            {
                error = "文件仍在原位置";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = $"移入{PlatformInfo.TrashName}失败：{ex.Message}";
            return false;
        }
    }
}
