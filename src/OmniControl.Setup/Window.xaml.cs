using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace OmniControl.Setup
{
    public partial class Window
    {
        private readonly bool _removes;
        private bool _isDone, _isBusy;

        internal Window(bool removes, bool isInstalled)
        {
            InitializeComponent();
            _removes = removes;
            VersionText.Text = removes ? "" : Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            Words.Text = removes ? "Програму буде видалено з комп’ютера. Вентилятори знову працюватимуть за правилами самого ноутбука."
                : isInstalled ? "На комп’ютері вже є OmniControl. Її буде оновлено, налаштування залишаться."
                : "Вентилятори, підсвітка, звук і пристрої в одній програмі. Далі вона оновлюється сама.";
            Choice.Content = removes ? "Видалити й мої налаштування" : "Запускати разом із Windows";
            Choice.IsChecked = !removes;
            if (!removes && isInstalled) Choice.Visibility = Visibility.Collapsed;
            Go.Content = removes ? "Видалити" : isInstalled ? "Оновити" : "Встановити";
        }

        private async void Go_Click(object sender, RoutedEventArgs e)
        {
            if (_isDone) { Close(); return; }
            _isBusy = true;
            (Go.Visibility, Choice.IsEnabled, CloseButton.IsEnabled) = (Visibility.Collapsed, false, false);
            Working.Visibility = Visibility.Visible;
            bool isChosen = Choice.IsChecked == true, keeps = Choice.Visibility != Visibility.Visible;
            var installer = new Installer((percent, step) => Dispatcher.BeginInvoke(new Action(() => { Step.Text = step; Bar.Width = Working.ActualWidth * percent / 100; })));
            string? problem = null;
            try { await Task.Run(() => { if (_removes) installer.Uninstall(isChosen); else installer.Install(keeps ? "keep" : isChosen ? "on" : "off", show: true); }); }
            catch (Exception ex) { problem = ex.Message; installer.Log("failed: " + ex); }
            _isBusy = false;
            _isDone = true;
            Working.Visibility = Choice.Visibility = Visibility.Collapsed;
            CloseButton.IsEnabled = true;
            Words.Text = problem ?? (_removes ? "OmniControl видалено." : "OmniControl встановлено й запущено. Її ярлик у меню «Пуск», а значок біля годинника.");
            (Go.Content, Go.Visibility) = ("Закрити", Visibility.Visible);
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Drag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { e.Cancel = _isBusy; base.OnClosing(e); }
    }
}
