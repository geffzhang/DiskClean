using System;
using AtomUI;
using AtomUI.Desktop.Controls;
using AtomUI.Localization;
using AtomUI.Theme;
using AtomUI.Theme.Algorithms;
using AtomUI.Theme.Configuration;
using Avalonia;

namespace DiskClean;

internal class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseAtomUIPlatformDetect()
            .WithAtomUIDefaultOptions()
            .UseAtomUI(builder =>
            {
                builder.UseLanguages(
                    LanguageTags.ZhCN,
                    [LanguageTags.ZhCN, LanguageTags.EnUS]);
                builder.WithInitialTheme(
                    IThemeManager.DEFAULT_THEME_ID,
                    new ThemeConfigBuilder()
                        .WithAlgorithms(ThemeAlgorithm.Default, ThemeAlgorithm.Dark)
                        .Build());
                builder.UseAlibabaSansFont();
                builder.UseDesktopControls();
            })
#if DEBUG
            .WithDeveloperTools()
#endif
            .LogToTrace();
}
