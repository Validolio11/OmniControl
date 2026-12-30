using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Input;
using System.Windows.Threading;
using OmniControl.Core.Services;

namespace OmniControl.App.ViewModels;

/// <summary>What the page of settings shows about a new version.</summary>
public enum UpdateStep { Newest, Checking, Found, Downloading, Ready, Installing, Failed }

// New versions of the program itself, from GitHub.
public sealed partial class MainViewModel
{
    private readonly Updater _updater = new();
    private DispatcherTimer? _updateTimer;
    private NewVersion? _newVersion;
    private string? _setup;
    private UpdateStep _updateStep;
    private int _updatePercent;
    private string _updateProblem = "";

    public ICommand Update { get; private set; } = null!;

    public static Version PresentVersion => typeof(MainViewModel).Assembly.GetName().Version ?? new(0, 0, 0);
    public string AppVersion => $"OmniControl {PresentVersion.ToString(3)}";
    public UpdateStep UpdateStep { get => _updateStep; private set { _updateStep = value; ShowUpdate(); } }
    public bool HasUpdate => _updateStep is UpdateStep.Found or UpdateStep.Downloading or UpdateStep.Ready or UpdateStep.Installing;
    public bool CanPressUpdate => _updateStep is not (UpdateStep.Checking or UpdateStep.Downloading or UpdateStep.Installing);
    public string UpdateText => _updateStep switch
    {
        UpdateStep.Checking => "Перевіряю…",
        UpdateStep.Found => $"Є версія {_newVersion?.Version}",
        UpdateStep.Downloading => $"Завантаження {_updatePercent}%",
        UpdateStep.Ready => $"Версія {_newVersion?.Version} готова",
        UpdateStep.Installing => "Встановлюю…",
        UpdateStep.Failed => _updateProblem,
        _ => _lastUpdateCheck == null ? "" : $"Найновіша, перевірено о {_lastUpdateCheck:HH:mm}"
    };
    public string UpdateButton => _updateStep is UpdateStep.Found or UpdateStep.Ready ? "Оновити" : "Перевірити";
    public string UpdateHint => _newVersion?.Notes is { Length: > 0 } notes ? notes[..Math.Min(notes.Length, 700)] : "Шукати нову версію на GitHub";
    private DateTime? _lastUpdateCheck;

    public bool UpdateAutomatically
    {
        get => Settings.UpdateAutomatically;
        set { Settings.UpdateAutomatically = value; _settingsService.Save(); OnPropertyChanged(); if (value) _ = CheckForUpdateAsync(); }
    }

    /// <summary>The folder of the installer, and null for a copy that lies elsewhere and has to be replaced by hand.</summary>
    internal static string? InstallFolder(string? exe)
        => exe != null && AutoStart.IsProtected(exe) && Path.GetDirectoryName(exe) is { } app && Path.GetFileName(app) == "app" && Path.GetDirectoryName(app) is { } root && File.Exists(Path.Combine(root, "Uninstall.exe")) ? root : null;
    private string? _installFolder = InstallFolder(Environment.ProcessPath);

    private void ShowUpdate()
    {
        foreach (var name in new[] { nameof(UpdateStep), nameof(HasUpdate), nameof(CanPressUpdate), nameof(UpdateText), nameof(UpdateButton), nameof(UpdateHint) }) OnPropertyChanged(name);
    }

    /// <summary>The switch shows what Windows really does, whoever has set it.</summary>
    private async Task ShowAutoStartAsync()
    {
        bool isOn = await Task.Run(() => { AutoStart.Repair(); return AutoStart.IsOn(); });
        if (_isDisposed || isOn == Settings.StartWithWindows) return;
        Settings.StartWithWindows = isOn;
        _settingsService.Save();
        OnPropertyChanged(nameof(StartWithWindows));
    }

    private void StartUpdates()
    {
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(6);
            _ = CheckForUpdateAsync();
        };
        _updateTimer.Start();
        if (Settings.LastVersion is { Length: > 0 } last && last != PresentVersion.ToString(3)) StatusToast = $"Програму оновлено до {PresentVersion.ToString(3)}";
        if (Settings.LastVersion == PresentVersion.ToString(3)) return;
        Settings.LastVersion = PresentVersion.ToString(3);
        _settingsService.Save();
    }

    /// <summary>One button: looks for a version, and installs the one that was found.</summary>
    internal async Task PressUpdateAsync()
    {
        if (!CanPressUpdate) return;
        if (_updateStep == UpdateStep.Ready) InstallUpdate();
        else if (_updateStep == UpdateStep.Found) await GetUpdateAsync(isAsked: true);
        else await CheckForUpdateAsync(isAsked: true);
    }

    internal async Task CheckForUpdateAsync(bool isAsked = false)
    {
        if (!CanPressUpdate || _updateStep == UpdateStep.Ready || _isDisposed) return;
        UpdateStep = UpdateStep.Checking;
        try
        {
            _newVersion = await _updater.CheckAsync(PresentVersion);
            _lastUpdateCheck = DateTime.Now;
        }
        catch (Exception)
        {
            // Without the net a silent check stays silent.
            _updateProblem = "GitHub не відповідає";
            UpdateStep = isAsked ? UpdateStep.Failed : UpdateStep.Newest;
            return;
        }
        UpdateStep = _newVersion == null ? UpdateStep.Newest : UpdateStep.Found;
        if (_newVersion == null)
        {
            // The installer of this version has done its work.
            if (_installFolder is { } done && IsAdministrator) try { Directory.Delete(Path.Combine(done, "update"), recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return;
        }
        if (Settings.UpdateAutomatically && _installFolder != null && IsAdministrator) await GetUpdateAsync(isAsked: false);
        else if (!isAsked) Notice?.Invoke("Є нова версія", $"OmniControl {_newVersion.Version}. Натисніть «Оновити» в налаштуваннях.", "settings");
    }

    private async Task GetUpdateAsync(bool isAsked)
    {
        if (_newVersion is not { } update) return;
        if (_installFolder is not { } root || !IsAdministrator)
        {
            // This copy was only unpacked somewhere; the installer from the page puts it right once and for all.
            OpenLink?.Execute(Updater.Page);
            return;
        }
        UpdateStep = UpdateStep.Downloading;
        try
        {
            _setup = await _updater.DownloadAsync(update, Path.Combine(root, "update"), new Progress<int>(p => { if (p != _updatePercent) { _updatePercent = p; OnPropertyChanged(nameof(UpdateText)); } }));
            UpdateStep = UpdateStep.Ready;
            if (isAsked || !_isWatched) InstallUpdate();
        }
        catch (Exception ex)
        {
            _updateProblem = ex is CryptographicException ? "Файл не справжній, його видалено" : "Не вдалося завантажити";
            UpdateStep = UpdateStep.Failed;
        }
    }

    /// <summary>The installer waits until this program has ended, puts the new one in its place and starts it again.</summary>
    private void InstallUpdate()
    {
        if (_setup is not { } setup || _isDisposed || IsInstalling) return;
        UpdateStep = UpdateStep.Installing;
        try { StartSetup(setup, _isWatched ? "/update /show" : "/update"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            _updateProblem = "Інсталятор не запустився";
            UpdateStep = UpdateStep.Failed;
        }
    }

    internal Action<string, string> StartSetup { get; set; } = (file, arguments) => Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })?.Dispose();

    /// <summary>The window was closed: the best moment for an update that is ready.</summary>
    private void OnNobodyLooks()
    {
        if (_updateStep == UpdateStep.Ready && Settings.UpdateAutomatically) InstallUpdate();
    }
}
