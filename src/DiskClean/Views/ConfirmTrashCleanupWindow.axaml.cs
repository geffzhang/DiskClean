using Avalonia.Controls;
using Avalonia.Interactivity;
using DiskClean.Services;

namespace DiskClean.Views;

public partial class ConfirmTrashCleanupWindow : Window
{
    public ConfirmTrashCleanupWindow()
        : this(PlatformInfo.IsWindows)
    {
    }

    public ConfirmTrashCleanupWindow(bool isWindows)
    {
        InitializeComponent();
        var viewModel = new ConfirmTrashCleanupViewModel(isWindows);
        DataContext = viewModel;

        ConfirmButton.IsEnabled = viewModel.CanConfirm;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConfirmTrashCleanupViewModel.CanConfirm))
                ConfirmButton.IsEnabled = viewModel.CanConfirm;
        };
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConfirmTrashCleanupViewModel { CanConfirm: true })
            Close(true);
    }
}
