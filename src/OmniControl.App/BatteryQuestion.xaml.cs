using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using OmniControl.App.ViewModels;

namespace OmniControl.App;

/// <summary>Asks once after the charger was unplugged. It does not take the keyboard, and without an answer it goes away and changes nothing.</summary>
public partial class BatteryQuestion : Window
{
    private const double Gap = 12;
    private readonly DispatcherTimer _patience = new() { Interval = TimeSpan.FromSeconds(60) };

    public BatteryQuestion(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        SourceInitialized += (_, _) => WindowCorners.Sharpen(this);
        SizeChanged += (_, _) => Place();
        _patience.Tick += (_, _) => Hide();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _patience.Stop(); };
    }

    public void Ask()
    {
        Show();
        Place();
        _patience.Stop();
        _patience.Start();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - Gap;
        Top = area.Bottom - ActualHeight - Gap;
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Alt+F4 is "not now"; the application closes the window for real on exit.
        if (System.Windows.Application.Current?.MainWindow?.IsLoaded == true) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }
}
