using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace OmniControl.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _show, _exit;
    private RegisteredWaitHandle? _showWait, _exitWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledDomainException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool createdNew = false;
        try { _singleInstanceMutex = new Mutex(true, "Global\\OmniControl_SingleInstance_Mutex", out createdNew); }
        catch (UnauthorizedAccessException) { } // it belongs to a copy with more rights
        if (!createdNew)
        {
            // The program is already there, so its window is what the user wants to see.
            if (!startMinimized) Handover.CallRunning();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        var mainWindow = new MainWindow(startMinimized);
        MainWindow = mainWindow;
        _show = Handover.ShowSignal();
        _exit = Handover.ExitSignal();
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => Dispatcher.InvokeAsync(mainWindow.ExitApplication), null, Timeout.Infinite, executeOnlyOnce: true);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.InvokeAsync(mainWindow.RestoreFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
        if (!startMinimized)
        {
            mainWindow.Show();
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        System.Windows.MessageBox.Show(
            $"Сталася помилка інтерфейсу OmniControl:\n{e.Exception.Message}\n\nДеталі збережено в %AppData%\\OmniControl\\crash.log",
            "OmniControl — Помилка",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnUnhandledDomainException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogCrash(ex);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        e.SetObserved();
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniControl");
            Directory.CreateDirectory(dir);
            var log = new FileInfo(Path.Combine(dir, "crash.log"));
            if (log.Exists && log.Length > 500_000) log.Delete();
            File.AppendAllText(log.FullName, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows ends the program without closing its window, and the sound has to be given back first.
        (MainWindow as MainWindow)?.ReleaseDevices();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _showWait?.Unregister(null);
            _exitWait?.Unregister(null);
            _show?.Dispose();
            _exit?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }
}
