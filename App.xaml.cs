using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CryoFile.Models;
using CryoFile.Services;
using CryoFile.Views;

namespace CryoFile;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "CryoFile-SingleInstance-Mutex-99211";
    private const string ActivateEventName = "CryoFile-Activate-Event-99211";

    private static Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;
    private MainWindow? _mainWindow;
    private bool _isPrimaryInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Keep WPF off GPU D3D surfaces so CryoFile uses ~0 MB VRAM while gaming.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        if (e.Args.Length > 0 && e.Args[0].Equals("/test", StringComparison.OrdinalIgnoreCase))
        {
            int code = Tests.VerificationTests.RunAll();
            Console.Out.Flush();
            Environment.Exit(code);
            return;
        }

        if (e.Args.Length > 0 && e.Args[0].Equals("/test-unit", StringComparison.OrdinalIgnoreCase))
        {
            int code = Tests.VerificationTests.RunUnitSafe();
            Console.Out.Flush();
            Environment.Exit(code);
            return;
        }

        if (e.Args.Length > 0 && e.Args[0].Equals("/test-updates", StringComparison.OrdinalIgnoreCase))
        {
            int code = Tests.UpdateVerificationTests.RunAll();
            Console.Out.Flush();
            Environment.Exit(code);
            return;
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            TrySignalExistingInstance();
            Shutdown();
            return;
        }

        _isPrimaryInstance = true;
        RegisterActivationWaitHandle();

        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        AppSettings settings = SettingsService.Instance.Current;
        UpdateStatusService.Instance.Restore(settings);

        var themeService = new ThemeService();
        AppTheme initialTheme = string.Equals(settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase)
            ? AppTheme.Dark
            : AppTheme.Light;
        themeService.ApplyTheme(initialTheme);

        _mainWindow = new MainWindow(
            new PageFileService(),
            new DiskHealthService(),
            new MemoryTweaksService(),
            new PowerService(),
            themeService);

        MainWindow = _mainWindow;
        _mainWindow.Show();

        MemoryTrimService.Instance.ScheduleTrim(MemoryTrimService.StartupDelay);
        MemoryTrimService.Instance.StartIdleMonitor(
            () => _mainWindow is { IsActive: false } || _mainWindow?.WindowState == WindowState.Minimized);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        MemoryTrimService.Instance.CancelPending(shuttingDown: true);

        if (_activateWait != null)
        {
            _activateWait.Unregister(null);
            _activateWait = null;
        }

        _activateEvent?.Dispose();
        _activateEvent = null;

        if (_isPrimaryInstance && _singleInstanceMutex != null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private void RegisterActivationWaitHandle()
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _activateWait = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                (_, timedOut) =>
                {
                    if (timedOut)
                    {
                        return;
                    }

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_mainWindow == null)
                        {
                            return;
                        }

                        if (_mainWindow.WindowState == WindowState.Minimized)
                        {
                            _mainWindow.WindowState = WindowState.Normal;
                        }

                        _mainWindow.Activate();
                        _mainWindow.Topmost = true;
                        _mainWindow.Topmost = false;
                        _mainWindow.Focus();
                    });
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch
        {
        }
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
            ev.Set();
        }
        catch
        {
        }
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
