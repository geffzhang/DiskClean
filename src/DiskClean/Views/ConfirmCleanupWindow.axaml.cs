using Avalonia.Controls;
using Avalonia.Interactivity;
using DiskClean.Models;

namespace DiskClean.Views;

public partial class ConfirmCleanupWindow : Window
{
    // 供 XAML 运行时加载器识别；实际应用内始终使用带参数的构造函数
    public ConfirmCleanupWindow()
        : this(new CleanupRequest(
            Array.Empty<CleanupTarget>(), CleanupMode.RecycleBin, false, string.Empty))
    {
    }

    public ConfirmCleanupWindow(CleanupRequest request)
    {
        InitializeComponent();
        var viewModel = new ConfirmViewModel(request);
        DataContext = viewModel;

        // 直接驱动按钮状态，不依赖任何绑定：即使 AOT 下绑定失效，确认流程也能走通
        ConfirmButton.IsEnabled = viewModel.CanConfirm;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConfirmViewModel.CanConfirm))
                ConfirmButton.IsEnabled = viewModel.CanConfirm;
        };
    }

    private void OnFillConfirmClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConfirmViewModel viewModel)
            viewModel.ConfirmText = viewModel.RequiredWord;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConfirmViewModel { CanConfirm: true })
            Close(true);
    }
}
