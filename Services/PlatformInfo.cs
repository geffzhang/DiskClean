namespace DiskClean.Services;

/// <summary>
/// 平台相关的路径、命令与显示名。业务代码统一走这里，避免散落 OperatingSystem 判断。
/// Windows 使用 Shell 回收站，macOS 使用 ~/.Trash，Linux 使用 XDG 回收站目录。
/// </summary>
public static class PlatformInfo
{
    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsMac => OperatingSystem.IsMacOS();
    public static bool IsLinux => OperatingSystem.IsLinux();

    public static string HomeDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string TrashShortName => IsMac ? "废纸篓" : "回收站";

    public static string TrashName => IsWindows
        ? "回收站"
        : IsMac
            ? "废纸篓（~/.Trash）"
            : "回收站（~/.local/share/Trash）";

    /// <summary>清理时移入的目录；Windows 通过 Shell API 处理，返回空字符串。</summary>
    public static string TrashDirectory
    {
        get
        {
            if (IsWindows) return string.Empty;
            if (IsMac) return Path.Combine(HomeDirectory, ".Trash");
            return Path.Combine(HomeDirectory, ".local", "share", "Trash", "files");
        }
    }

    /// <summary>「回收站」按钮要打开的目标。</summary>
    public static string TrashOpenTarget => IsWindows
        ? "shell:RecycleBinFolder"
        : TrashDirectory;

    public static string ShellOpenCommand => IsWindows
        ? "explorer.exe"
        : IsMac ? "open" : "xdg-open";
}
