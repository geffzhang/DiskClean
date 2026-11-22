using System.IO;

namespace DiskClean.Services;

/// <summary>
/// 永久删除（不进入回收站）。只在用户显式开启「直接删除」模式、
/// 并通过专用确认词二次确认后才会被调用。
/// 相比 SHFileOperation，这里支持长路径，并能处理只读文件。
/// </summary>
internal static class PermanentDelete
{
    public static bool Delete(string path, out string? error)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);

            File.Delete(path);
            if (File.Exists(path))
            {
                error = "系统未报错但文件仍存在";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = "永久删除失败：" + ex.Message;
            return false;
        }
    }
}
