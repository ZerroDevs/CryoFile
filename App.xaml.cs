using System.Windows;
using System.Windows.Threading;
using CryoFile.Services;
using CryoFile.Views;

namespace CryoFile;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var themeService = new ThemeService();
        themeService.ApplyTheme(AppTheme.Light);

        var pageFileService = new PageFileService();
        var diskHealthService = new DiskHealthService();
        var memoryTweaksService = new MemoryTweaksService();
        var powerService = new PowerService();

        var mainWindow = new MainWindow(
            pageFileService,
            diskHealthService,
            memoryTweaksService,
            powerService,
            themeService);

        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"An unexpected error occurred:\n\n{e.Exception.Message}",
            "CryoFile",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
    }
}
