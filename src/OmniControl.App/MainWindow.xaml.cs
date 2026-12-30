using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OmniControl.App.ViewModels;
using OmniControl.Core.Services;
using Forms = System.Windows.Forms;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace OmniControl.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly TrayPanel _panel;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private Forms.NotifyIcon? _trayIcon;
    private bool _isRealExit;
    private string _noticeScene = "devices";

    public MainWindow(bool startMinimized = false)
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
        _panel = new TrayPanel(_vm, RestoreFromTray);

        SetupSystemTray();
        StateChanged += (_, _) => UpdateFramePadding();
        SizeChanged += (_, _) => UpdateFramePadding();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(UpdateFramePadding);
        SourceInitialized += (_, _) => WindowCorners.Sharpen(this);
        _vm.PropertyChanged += OnViewModelChanged;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); FadeToast(0); };

        // Sensors are read only while someone looks at them.
        IsVisibleChanged += (_, _) => UpdateWatching();
        StateChanged += (_, _) => UpdateWatching();
        _panel.IsVisibleChanged += (_, _) => UpdateWatching();

        if (startMinimized)
        {
            Hide();
            _ = _vm.InitializeAsync();
        }
        else
        {
            Loaded += async (_, _) => await _vm.InitializeAsync();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.StatusToast) && !string.IsNullOrWhiteSpace(_vm.StatusToast))
            Dispatcher.InvokeAsync(() =>
            {
                ToastText.Text = _vm.StatusToast;
                FadeToast(1);
                _toastTimer.Stop();
                _toastTimer.Start();
            });

        if (e.PropertyName == nameof(MainViewModel.CurrentScene) && SystemParameters.ClientAreaAnimation)
            Stage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    private void UpdateWatching()
        => _vm.IsWatched = (IsVisible && WindowState != WindowState.Minimized) || _panel.IsVisible;

    public void ReleaseDevices() => _vm.Dispose();

    private void FadeToast(double opacity)
        => Toast.BeginAnimation(OpacityProperty,
            new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 160 : 0)));

    // ===== Keys and search =====

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) OpenSearch();
        else if (e.Key == Key.Escape && _vm.IsSearching) _vm.IsSearching = false;
        else if (e.Key == Key.Escape && _vm.SceneId == "actions") _vm.Open("devices");
        else if (e.Key == Key.Escape && _vm.SceneId != MainViewModel.Home) _vm.Open(MainViewModel.Home);
        else return;
        e.Handled = true;
    }

    private void Search_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        _vm.IsSearching = true;
        Search.UpdateLayout();
        Search.Focus();
        Search.SelectAll();
    }

    private void Search_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _vm.FoundScenes.Count == 0) return;
        _vm.Open(_vm.FoundScenes[0].Id);
        e.Handled = true;
    }

    // ===== Tray =====

    private void SetupSystemTray()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Visible = true,
            Text = "OmniControl"
        };

        // Left click opens the panel; profiles live there. The menu keeps only what the panel lacks.
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Відкрити OmniControl", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Вихід", null, (_, _) => ExitApplication());
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.BalloonTipClicked += (_, _) => { RestoreFromTray(); _vm.Open(_noticeScene); };
        _vm.Notice += (title, text, scene) =>
        {
            _noticeScene = scene;
            _trayIcon?.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.Warning);
        };
        var question = new BatteryQuestion(_vm);
        _vm.BatteryQuestion += ask => Dispatcher.InvokeAsync(() => { if (ask) question.Ask(); else question.Hide(); });
        _trayIcon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _panel.Toggle(); };
    }

    private static Icon CreateTrayIcon()
    {
        var uri = new Uri("pack://application:,,,/OmniControl;component/Assets/OmniControl.ico");
        using var stream = System.Windows.Application.GetResourceStream(uri).Stream;
        return new Icon(stream, 32, 32);
    }

    internal void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    internal void ExitApplication()
    {
        _isRealExit = true;
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.ContextMenuStrip?.Dispose();
            _trayIcon.Icon?.Dispose();
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _vm.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isRealExit && _vm.Settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!_isRealExit) ExitApplication();
        base.OnClosing(e);
    }

    // Maximized WindowChrome may extend outside the work area by the invisible
    // native resize frame. Measure each edge in device pixels on the current monitor.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    private void UpdateFramePadding()
    {
        MaximizeButton.Tag = FindResource(WindowState == WindowState.Maximized ? "IRestore" : "IMax");
        if (WindowState != WindowState.Maximized)
        {
            FrameBorder.Padding = default;
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(hwnd, out var window) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor))
        {
            FrameBorder.Padding = SystemParameters.WindowResizeBorderThickness;
            return;
        }

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var work = monitor.Work;
        FrameBorder.Padding = new Thickness(
            Math.Max(0, work.Left - window.Left) / dpi.DpiScaleX,
            Math.Max(0, work.Top - window.Top) / dpi.DpiScaleY,
            Math.Max(0, window.Right - work.Right) / dpi.DpiScaleX,
            Math.Max(0, window.Bottom - work.Bottom) / dpi.DpiScaleY);
    }

    // ===== Caption =====

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        if (ElevationHelper.RestartAsAdministrator())
            ExitApplication();
    }
}
