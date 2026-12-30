using System.Diagnostics;
using System.Management;
using System.ServiceProcess;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;

namespace OmniControl.Plugins.Drivers;

/// <summary>
/// Full driver inventory, native Windows Update Agent driver scanner/installer,
/// Winget upgrade checker, vendor BIOS/driver smart links, and bloatware process monitor.
/// </summary>
public sealed class WindowsDriverUpdatePlugin : IDriverUpdatePlugin
{
    private readonly Dictionary<string, dynamic> _cachedWuUpdates = new();
    private readonly object _wuLock = new();

    public string Id => "drivers.windows";
    public string Name => "Driver Scanner & Windows Update Hub";
    public string Description => "Інвентаризація драйверів (PnP), пошук і встановлення WHQL-драйверів через Windows Update API, перевірка Winget та монітор фонового ПЗ.";
    public string Version => "1.0.0";
    public bool RequiresElevation => false;
    public bool IsSupported => true;
    public bool IsEnabled { get; set; } = true;
    public string StatusMessage { get; private set; } = "Готовий до сканування драйверів";

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        StatusMessage = ElevationHelper.IsAdministrator()
            ? "Активно (сканування + встановлення драйверів Windows Update)"
            : "Активно (сканування; для встановлення драйверів потрібні права адміністратора)";
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DriverItemInfo>> ScanInstalledDriversAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<DriverItemInfo>>(() =>
    {
        var drivers = new Dictionary<string, DriverItemInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in DeviceNode.Present())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string version = node.Text(DeviceProperty.DriverVersion) ?? "";
            bool broken = node.HasProblem;
            // A device without any driver is worth showing only because it does not work.
            if (version.Length == 0 && !broken || node.Name is not { } name) continue;
            if (drivers.TryGetValue($"{name}|{version}", out var same))
            {
                same.HasProblem |= broken;
                continue;
            }
            drivers[$"{name}|{version}"] = new DriverItemInfo
            {
                DeviceName = name,
                DeviceClass = MapFriendlyClass(node.Text(DeviceProperty.Class)),
                Manufacturer = node.Text(DeviceProperty.DriverProvider) ?? node.Text(DeviceProperty.Manufacturer) ?? "",
                DriverVersion = version,
                DriverDate = node.Date(DeviceProperty.DriverDate),
                HardwareId = node.Text(DeviceProperty.HardwareIds) ?? "",
                HasProblem = broken
            };
        }
        return drivers.Values.OrderByDescending(d => d.HasProblem).ThenBy(d => d.DeviceClass).ThenBy(d => d.DeviceName).ToList();
    }, cancellationToken);

    public async Task<IReadOnlyList<AvailableUpdateInfo>> CheckWindowsUpdatesAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // Windows cannot be interrupted while it searches, so whoever has waited enough goes on without it.
        return await Task.Run<IReadOnlyList<AvailableUpdateInfo>>(() =>
        {
            var found = new List<AvailableUpdateInfo>();
            try
            {
                progress?.Report("Підключення до Windows Update Agent...");
                var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (sessionType == null)
                {
                    progress?.Report("Windows Update COM API недоступний.");
                    return found;
                }

                dynamic session = Activator.CreateInstance(sessionType)!;
                session.ClientApplicationID = "OmniControl";
                dynamic searcher = session.CreateUpdateSearcher();

                progress?.Report("Пошук офіційних драйверів (WHQL) у Windows Update...");
                dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Driver'");

                lock (_wuLock)
                {
                    _cachedWuUpdates.Clear();
                    int count = (int)result.Updates.Count;
                    for (int i = 0; i < count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        dynamic upd = result.Updates.Item(i);
                        string id = (string)upd.Identity.UpdateID;
                        string title = (string)upd.Title;
                        string desc = (string)(upd.Description ?? "");
                        long maxBytes = 0;
                        try { maxBytes = Convert.ToInt64(upd.MaxDownloadSize); } catch { }

                        _cachedWuUpdates[id] = upd;
                        found.Add(new AvailableUpdateInfo
                        {
                            Id = id,
                            Title = title,
                            Source = "Windows Update (WHQL)",
                            Version = ExtractDriverVersion(upd),
                            SizeText = maxBytes > 0 ? $"{maxBytes / (1024.0 * 1024.0):0.0} МБ" : "",
                            Description = desc,
                            CanAutoInstall = true
                        });
                    }
                }

                progress?.Report(found.Count == 0
                    ? "Усі драйвери Windows Update актуальні."
                    : $"Знайдено оновлень драйверів: {found.Count}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException($"Windows Update не відповідає: {ex.Message}", ex);
            }

            return found;
        }, cancellationToken).WaitAsync(cancellationToken);
    }

    public Task<IReadOnlyList<AvailableUpdateInfo>> CheckGraphicsDriverAsync(CancellationToken cancellationToken = default) => NvidiaDriver.CheckAsync(cancellationToken);

    /// <summary>Downloads and installs one driver.</summary>
    public Task<(bool Success, string Message)> InstallUpdateAsync(AvailableUpdateInfo update, IProgress<DriverProgress>? progress = null, CancellationToken cancellationToken = default)
        => update.DownloadUrl != null
            ? NvidiaDriver.InstallAsync(update, progress, cancellationToken)
            : Task.Run(() => InstallFromWindowsUpdate(update.Id, progress), cancellationToken);

    private (bool Success, string Message) InstallFromWindowsUpdate(string id, IProgress<DriverProgress>? progress)
    {
        if (!ElevationHelper.IsAdministrator()) return (false, "Потрібні права адміністратора");
        try
        {
            var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
            var listType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl");
            dynamic? update;
            lock (_wuLock) _cachedWuUpdates.TryGetValue(id, out update);
            if (sessionType == null || listType == null) return (false, "Windows Update недоступний");
            if (update == null) return (false, "Перевірте оновлення ще раз");

            if (!(bool)update.EulaAccepted) update.AcceptEula();
            dynamic list = Activator.CreateInstance(listType)!;
            list.Add(update);
            dynamic session = Activator.CreateInstance(sessionType)!;

            progress?.Report(new DriverProgress("Завантаження"));
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = list;
            int downloaded = (int)downloader.Download().ResultCode;
            if (downloaded is not (2 or 3)) return (false, "Не вдалося завантажити");

            progress?.Report(new DriverProgress("Встановлення"));
            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = list;
            dynamic result = installer.Install();
            dynamic one = result.GetUpdateResult(0);
            int code = (int)one.ResultCode;
            return code switch
            {
                2 => (true, (bool)result.RebootRequired ? "Встановлено, потрібне перезавантаження" : "Встановлено"),
                3 => (true, (bool)result.RebootRequired ? "Встановлено з попередженнями, потрібне перезавантаження" : "Встановлено з попередженнями"),
                _ => (false, $"Не встановлено, код 0x{(int)one.HResult:X8}")
            };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException)
        {
            return (false, ex.Message);
        }
    }

    public async Task<IReadOnlyList<AvailableUpdateInfo>> CheckWingetUpgradesAsync(CancellationToken cancellationToken = default)
    {
        return await Task.Run<IReadOnlyList<AvailableUpdateInfo>>(() =>
        {
            var list = new List<AvailableUpdateInfo>();
            try
            {
                var psi = new ProcessStartInfo("winget", "upgrade --accept-source-agreements --disable-interactivity")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8
                };

                using var proc = Process.Start(psi);
                if (proc == null) return list;

                // It may wait for a source for ever; the errors are read as well, or a full pipe would stop it.
                var (text, _) = (proc.StandardOutput.ReadToEndAsync(cancellationToken), proc.StandardError.ReadToEndAsync(cancellationToken));
                string output;
                try { output = text.WaitAsync(TimeSpan.FromSeconds(90), cancellationToken).GetAwaiter().GetResult(); }
                catch (Exception ex) when (ex is System.TimeoutException or OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch (Exception gone) when (gone is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    throw;
                }

                var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                bool headerPassed = false;
                foreach (var raw in lines)
                {
                    var line = raw.Trim();
                    if (line.StartsWith("---"))
                    {
                        headerPassed = true;
                        continue;
                    }
                    if (!headerPassed) continue;
                    if (line.Contains("upgrades available", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("оновлень", StringComparison.OrdinalIgnoreCase))
                        break;

                    // Split on 2+ spaces to preserve names
                    var cols = System.Text.RegularExpressions.Regex.Split(line, @"\s{2,}");
                    if (cols.Length >= 4)
                    {
                        list.Add(new AvailableUpdateInfo
                        {
                            Id = cols[1].Trim(),
                            Title = cols[0].Trim(),
                            Source = "Winget",
                            Version = $"{cols[2].Trim()} → {cols[3].Trim()}",
                            SizeText = "Winget",
                            Description = $"ID пакету: {cols[1].Trim()}",
                            CanAutoInstall = false
                        });
                    }
                }
            }
            catch (Exception ex) when (ex is not (System.TimeoutException or OperationCanceledException)) { }

            return list;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<AvailableUpdateInfo>> GetVendorManualLinksAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<AvailableUpdateInfo>>(() =>
        {
            var links = new List<AvailableUpdateInfo>();
            string board = string.Empty;
            var gpus = new List<string>();

            try
            {
                using var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
                using var found = s.Get();
                foreach (ManagementObject o in found)
                    using (o) board = $"{o["Manufacturer"]} {o["Product"]}".Trim();
            }
            catch { }

            try
            {
                using var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
                using var found = s.Get();
                foreach (ManagementObject o in found)
                    using (o)
                    {
                        var n = o["Name"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(n)) gpus.Add(n);
                    }
            }
            catch { }

            if (board.Contains("GIGABYTE", StringComparison.OrdinalIgnoreCase) || board.Contains("AORUS", StringComparison.OrdinalIgnoreCase))
            {
                links.Add(new AvailableUpdateInfo
                {
                    Id = "vendor_gigabyte",
                    Title = $"Офіційна підтримка BIOS та драйверів ({board})",
                    Source = "Офіційний сайт GIGABYTE",
                    Version = "BIOS / Чипсет / LAN",
                    SizeText = "Веб-сторінка",
                    Description = "Завантажуйте BIOS та драйвери напряму без встановлення Gigabyte Control Center.",
                    ExternalUrl = "https://www.gigabyte.com/Support/Consumer/Download"
                });
            }

            if (gpus.Any(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
            {
                links.Add(new AvailableUpdateInfo
                {
                    Id = "vendor_nvidia",
                    Title = "Драйвери NVIDIA GeForce (чистий інсталятор)",
                    Source = "Офіційний сайт NVIDIA",
                    Version = "Game Ready / Studio",
                    SizeText = "Веб-сторінка",
                    Description = "Офіційна сторінка драйверів RTX (можна ставити без GeForce Experience / NVIDIA App).",
                    ExternalUrl = "https://www.nvidia.com/Download/index.aspx"
                });
            }

            if (gpus.Any(g => g.Contains("Intel", StringComparison.OrdinalIgnoreCase)))
            {
                links.Add(new AvailableUpdateInfo
                {
                    Id = "vendor_intel",
                    Title = "Intel Graphics, Wi-Fi та Bluetooth драйвери",
                    Source = "Офіційний сайт Intel",
                    Version = "WHQL",
                    SizeText = "Веб-сторінка",
                    Description = "Офіційні драйвери вбудованої графіки Intel, Wi-Fi та Bluetooth.",
                    ExternalUrl = "https://www.intel.com/content/www/us/en/download-center/home.html"
                });
            }

            links.Add(new AvailableUpdateInfo
            {
                Id = "vendor_sdio",
                Title = "Snappy Driver Installer Origin (SDIO) — офлайн/онлайн база драйверів",
                Source = "Open-Source",
                Version = "Portable (0% у фоні)",
                SizeText = "Веб-сторінка",
                Description = "Найкращий відкритий інструмент для одноразового оновлення рідкісних драйверів чипсета/аудіо.",
                ExternalUrl = "https://www.glenn.delahoy.com/snappy-driver-installer-origin/"
            });

            return links;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<VendorBloatwareStatus>> ScanVendorBloatwareAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<VendorBloatwareStatus>>(() =>
        {
            var suites = new (string Vendor, string App, string[] Keywords, string Tip)[]
            {
                ("GIGABYTE", "Gigabyte Control Center (GCC)",
                    new[] { "gigabyte", "aorus", "gbt_", "gbservice", "gccservice", "gcc_" },
                    "Можна безпечно вимкнути з автозавантаження — OmniControl керує WMI EC напряму."),
                ("ASUS", "Armoury Crate / Aura",
                    new[] { "armourycrate", "lightingservice", "roglive", "acpowernotification", "asusframework", "asusupdatecheck", "asussystem" },
                    "Для повного видалення використовуйте офіційний Armoury Crate Uninstall Tool та вимкніть опцію в BIOS."),
                ("SteelSeries", "SteelSeries GG / Sonar",
                    new[] { "steelseries", "sonar.vad", "ggsonar" },
                    "Збережіть профіль у пам'ять девайса та вимкніть GG з автозавантаження; для звуку використовуйте EQ у OmniControl.")
            };

            var processes = Process.GetProcesses();
            ServiceController[] services = Array.Empty<ServiceController>();
            bool servicesRead = false;
            try
            {
                services = ServiceController.GetServices();
                servicesRead = true;
            }
            catch { }

            var results = new List<VendorBloatwareStatus>();
            try
            {
                foreach (var suite in suites)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int procCount = 0;
                    long totalBytes = 0;

                    foreach (var p in processes)
                    {
                        try
                        {
                            var pname = p.ProcessName.ToLowerInvariant();
                            if (pname == "gcc" && suite.Vendor == "GIGABYTE" ? false : suite.Keywords.Any(k => pname.Contains(k)))
                            {
                                procCount++;
                                totalBytes += p.WorkingSet64;
                            }
                        }
                        catch { }
                    }

                    int svcCount = 0;
                    foreach (var s in services)
                    {
                        try
                        {
                            var sname = (s.ServiceName + " " + s.DisplayName).ToLowerInvariant();
                            if (s.Status == ServiceControllerStatus.Running &&
                                suite.Keywords.Any(k => sname.Contains(k)))
                            {
                                svcCount++;
                            }
                        }
                        catch { }
                    }

                    results.Add(new VendorBloatwareStatus
                    {
                        VendorName = suite.Vendor,
                        AppName = suite.App,
                        RunningProcessCount = procCount,
                        MemoryUsageMb = Math.Round(totalBytes / (1024.0 * 1024.0), 1),
                        RunningServiceCount = svcCount,
                        Recommendation = procCount > 0 || svcCount > 0
                            ? suite.Tip
                            : servicesRead ? "Чисто! Жодного фонового процесу чи служби не запущено."
                            : "Фонових процесів не знайдено (список служб Windows недоступний)."
                    });
                }
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
                foreach (var s in services) s.Dispose();
            }

            return (IReadOnlyList<VendorBloatwareStatus>)results;
        }, cancellationToken);
    }

    private static string ExtractDriverVersion(dynamic upd)
    {
        try
        {
            // Windows Update gives only the date apart from the title.
            return ((DateTime)upd.DriverVerDate).ToString("yyyy-MM-dd");
        }
        catch { }
        return "WHQL";
    }

    private static string MapFriendlyClass(string? rawClass)
    {
        if (string.IsNullOrWhiteSpace(rawClass)) return "Інше";
        return rawClass.ToUpperInvariant() switch
        {
            "DISPLAY" => "Відеокарта (GPU)",
            "NET" => "Мережа / Wi-Fi",
            "BLUETOOTH" => "Bluetooth",
            "MEDIA" or "AUDIOENDPOINT" => "Аудіо",
            "USB" or "HIDCLASS" or "MOUSE" or "KEYBOARD" => "USB / Периферія",
            "DISKDRIVE" or "SCSIADAPTER" => "Накопичувачі",
            "SYSTEM" or "PROCESSOR" => "Чипсет / Система",
            "FIRMWARE" => "BIOS / Firmware",
            _ => rawClass
        };
    }

    public void Dispose()
    {
        lock (_wuLock)
        {
            foreach (var upd in _cachedWuUpdates.Values)
            {
                try { if (System.Runtime.InteropServices.Marshal.IsComObject(upd)) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(upd); } catch { }
            }
            _cachedWuUpdates.Clear();
        }
    }
}
