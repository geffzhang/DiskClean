using System.IO;
using AtomUI.Desktop.Controls;
using Avalonia.Platform.Storage;
using DiskClean.ViewModels;
using DiskClean.Views;

namespace DiskClean;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Windows 用 ICO；macOS / Linux 用 PNG（Avalonia 的 ICO 解码在非 Windows 上不可靠）
        try
        {
            var iconName = OperatingSystem.IsWindows() ? "DiskClean.ico" : "DiskClean-256.png";
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", iconName);
            if (File.Exists(iconPath))
                Icon = new Avalonia.Controls.WindowIcon(iconPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 图标只影响外观，加载失败不能阻止窗口启动
        }

        var vm = new MainViewModel();
        vm.ConfirmCleanupAsync = async request =>
        {
            try
            {
                var dialog = new ConfirmCleanupWindow(request);
                return await dialog.ShowDialog<bool>(this);
            }
            catch (Exception ex)
            {
                vm.Log("【确认】弹出确认窗口失败：" + ex);
                return false;
            }
        };
        vm.ConfirmTrashCleanupAsync = () =>
        {
            var dialog = new ConfirmTrashCleanupWindow();
            return dialog.ShowDialog<bool>(this);
        };

        // 使用平台原生目录选择对话框；任何异常都降级为手工输入，不让窗口崩溃。
        vm.PickFolderAsync = async () =>
        {
            try
            {
                var provider = StorageProvider;
                if (!provider.CanOpen)
                {
                    vm.Log("当前平台不支持目录选择对话框，请手工输入路径");
                    return null;
                }

                var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "选择要扫描的目录",
                    AllowMultiple = false
                });
                if (folders.Count == 0) return null;
                return folders[0].TryGetLocalPath() ?? folders[0].Path.LocalPath;
            }
            catch (Exception ex)
            {
                vm.Log("目录选择失败：" + ex.Message + "（可继续手工输入路径）");
                return null;
            }
        };

        // 清理完成后强制重建整棵视觉树的绑定，确保列表、清单与统计立即反映新数据。
        vm.ResultsRefreshed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var current = DataContext;
            DataContext = null;
            DataContext = current;
            // 清理结束后自动切到「清理清单」，让用户直接看到本次删除结果
            MainTabs.SelectedIndex = 5;
        });

        DataContext = vm;
    }
}
