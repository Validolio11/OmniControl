using System.Collections.ObjectModel;
using System.Windows.Input;
using OmniControl.App.Views;

namespace OmniControl.App.ViewModels;

// Scenes, search, and the numbers they show.
public sealed partial class MainViewModel
{
    public const string Home = "home";
    private readonly Dictionary<string, Scene> _scenes = new();

    private Scene _currentScene = null!;
    public Scene CurrentScene
    {
        get => _currentScene;
        private set { _currentScene = value; OnPropertyChanged(); OnPropertyChanged(nameof(SceneId)); }
    }
    public string SceneId => CurrentScene.Id;

    public ICommand OpenScene { get; private set; } = null!;

    public void Open(string id)
    {
        CurrentScene = _scenes[id];
        IsSearching = false;
        if (id == "drivers") _ = OpenDriversAsync();
        if (id == "devices") _ = Task.WhenAll(RefreshDevicesAsync(), RefreshAudioAsync(), RefreshDeviceSettingsAsync());
        if (id == "keys") _ = KeyMap.RefreshAsync();
        if (id == "actions" && _isReady && DeviceView == "headset") _ = CheckNovaAsync();
        if (id == "audio") _ = RefreshAudioAsync();
    }

    private void BuildScenes()
    {
        void Add(string id, string name, string icon, string keywords) => _scenes[id] = new Scene(id, name, Icons.Get(icon), keywords);

        Add(Home, "OmniControl", "IBalance", "головна режим графіка відеокарта nvidia intel баланс батарея економія mux optimus");
        Add("fans", "Вентилятори", "IFan", "оберти охолодження крива шум кулер швидкість профіль тихий баланс ігровий турбо потужність");
        Add("light", "Підсвітка", "ILight", "світло колір rgb яскравість клавіатура ефект зони openrgb rog falchion " +
            string.Join(' ', LightOption.All.Select(option => option.Name)));
        Add("audio", "Звук", "ISound", "гучність мікрофон навушники динаміки еквалайзер бас голос музика баланс");
        Add("devices", "Пристрої", "IMouse", "миша клавіатура навушники dpi швидкість вказівника прокручування повтор клавіш баланс діагностика периферія usb bluetooth");
        Add("keys", "Клавіші", "IKeyboard", "клавіатура перепризначення перепризначити макрос дія falchion rog кнопка");
        Add("actions", "Дії пристроїв", "ISettings", "точність кнопки жести панель реакція спалах післясвітіння бездіяльність falchion keris nova 5x приймач omni блютуз");
        Add("drivers", "Драйвери", "IDrive", "оновлення завантажити встановити windows update nvidia winget версія програми");
        Add("settings", "Налаштування", "ISettings", "клавіша windows сенсорна панель тачпад dynamic boost автозапуск трей монітор сон гібернація екран модулі інтервал датчики");
        Add("cpu", "Процесор", "ICpu", "cpu температура навантаження ват");
        Add("gpu", "Відеокарта", "IGpu", "gpu температура навантаження ват nvidia");
        Add("memory", "Пам’ять", "IMemory", "ram озп пам'ять");
        Add("battery", "Батарея", "IBattery", "заряд ліміт акумулятор живлення економія зарядка попередження");

        OpenScene = new RelayCommand(p => Open(p?.ToString() ?? Home));
        _currentScene = _scenes[Home];
    }

    // ===== Search =====

    public ObservableCollection<Scene> FoundScenes { get; } = new();

    private bool _isSearching;
    public bool IsSearching
    {
        get => _isSearching;
        set
        {
            _isSearching = value;
            if (!value) SearchText = "";
            OnPropertyChanged();
        }
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value ?? string.Empty;
            FoundScenes.Clear();
            if (_searchText.Trim().Length > 0)
                foreach (var scene in _scenes.Values.Where(s => s.Matches(_searchText)).Take(5)) FoundScenes.Add(scene);
            OnPropertyChanged();
            OnPropertyChanged(nameof(NothingFound));
        }
    }
    public bool NothingFound => _searchText.Trim().Length > 0 && FoundScenes.Count == 0;

    // ===== Readings =====

    public ThermalView Cpu => new(Snapshot.CpuTempC, Snapshot.CpuLoadPercent, Snapshot.CpuPowerWatts, _cpuSamples.ToArray());
    public ThermalView Gpu => new(Snapshot.GpuTempC, Snapshot.GpuLoadPercent, Snapshot.GpuPowerWatts, _gpuSamples.ToArray());

    public double? MemoryPercent => Snapshot is { MemoryUsedGb: double used, MemoryTotalGb: > 0 and double total }
        ? Math.Clamp(100 * used / total, 0, 100) : null;
    public string MemoryText => MemoryPercent is double p ? $"{p:0}%" : "—";
    public string MemoryUsed => MemoryPercent.HasValue ? $"{Snapshot.MemoryUsedGb:0.0}" : "—";
    public string MemoryTotal => MemoryPercent.HasValue ? $"{Snapshot.MemoryTotalGb:0.#}" : "—";
    public Tone MemoryTone => MemoryPercent switch { >= 95 => Tone.Hot, >= 80 => Tone.Warm, _ => Tone.Calm };

    public string BatteryText => Snapshot.BatteryPercent is int p ? $"{p}%" : "—";
    public string BatteryHealthText => Snapshot.BatteryHealthPercent is int p ? $"{p}%" : "—";
    public bool IsCharging => Snapshot.IsCharging == true;
    public Tone BatteryTone => IsCharging ? Tone.Calm : Snapshot.BatteryPercent switch { <= 10 => Tone.Hot, <= 20 => Tone.Warm, _ => Tone.Calm };

    public string ProfileName => MapProfileName(ActiveProfile);
    /// <summary>From 1 to 4, for the ring around the temperature.</summary>
    public double ProfileLevel => (int)ActiveProfile + 1;

    /// <summary>Up to date, old, broken.</summary>
    public IReadOnlyList<double> DriverShares { get; private set; } = new double[3];
    public int DriversFine => (int)DriverShares[0];
    public int DriversOld => (int)DriverShares[1];
    public int DriversBroken => (int)DriverShares[2];
    /// <summary>Marks the drivers icon: something can be installed or does not work.</summary>
    public bool DriversNeedLook => AvailableUpdates.Any(u => u.CanInstall) || DriversBroken > 0;

    private void CountDrivers()
    {
        DriverShares = new double[]
        {
            _allDrivers.Count(d => !d.HasProblem && !d.IsOutdatedHint),
            _allDrivers.Count(d => !d.HasProblem && d.IsOutdatedHint),
            _allDrivers.Count(d => d.HasProblem)
        };
        OnPropertyChanged(nameof(DriverShares));
        OnPropertyChanged(nameof(DriversFine));
        OnPropertyChanged(nameof(DriversOld));
        OnPropertyChanged(nameof(DriversBroken));
        OnPropertyChanged(nameof(DriversNeedLook));
    }

    private void NameDevices()
    {
        _scenes["audio"].Found = string.Join(' ', AudioItems.Select(a => a.Name));
        _scenes["devices"].Found = string.Join(' ', Devices.Select(d => d.Name));
    }
}
