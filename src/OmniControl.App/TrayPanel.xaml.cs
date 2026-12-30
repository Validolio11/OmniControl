using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using OmniControl.App.ViewModels;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace OmniControl.App;

/// <summary>Quick controls above the tray icon. Hides as soon as it loses focus.</summary>
public partial class TrayPanel : Window
{
    private const double Gap = 12;
    private readonly MainViewModel _vm;
    private readonly Action _openMain;
    private DateTime _hiddenAt;

    public TrayPanel(MainViewModel vm, Action openMain)
    {
        InitializeComponent();
        _vm = vm;
        _openMain = openMain;
        DataContext = vm;
        SourceInitialized += (_, _) => WindowCorners.Sharpen(this);
        SizeChanged += (_, _) => Place();
        Deactivated += (_, _) => { _hiddenAt = DateTime.UtcNow; Hide(); };
    }

    public void Toggle()
    {
        // Clicking the tray icon first takes focus away, which has just hidden the panel.
        if (IsVisible || DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(250))
        {
            Hide();
            return;
        }
        Show();
        Place();
        Activate();
        // Volume may have been changed elsewhere since the last look.
        _ = _vm.RefreshAudioAsync();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - Gap;
        Top = area.Bottom - ActualHeight - Gap;
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _openMain();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Hide();
        base.OnKeyDown(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Alt+F4 hides the panel; the application closes it for real on exit.
        if (System.Windows.Application.Current?.MainWindow?.IsLoaded == true) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }
}
