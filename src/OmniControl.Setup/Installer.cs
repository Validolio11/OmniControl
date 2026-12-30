using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace OmniControl.Setup
{
    /// <summary>
    /// Puts the program into Program Files, or takes it away. The new version is unpacked beside the old one, which goes on working
    /// meanwhile, and the two are exchanged in a moment. When the new one does not start, the old one comes back.
    /// </summary>
    internal sealed class Installer
    {
        private const string Name = "OmniControl", ShowSignal = @"Global\OmniControl_Show", ExitSignal = @"Global\OmniControl_Exit";
        private const string Listed = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OmniControl";
        private readonly string _root;
        private readonly Action<int, string> _tell;

        public Installer(Action<int, string> tell, string? root = null)
        {
            _tell = tell;
            _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Name);
        }

        private string App => Path.Combine(_root, "app");
        private string Fresh => Path.Combine(_root, "app.new");
        private string Old => Path.Combine(_root, "app.old");
        private string Exe => Path.Combine(App, Name + ".exe");
        private string Remover => Path.Combine(_root, "Uninstall.exe");
        private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Name + ".lnk");
        public bool IsInstalled => File.Exists(Exe);

        public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains("payload.zip");

        // ===== Install and update =====

        /// <param name="withWindows">"on", "off" or "keep".</param>
        public void Install(string withWindows, bool show)
        {
            Log("install " + Assembly.GetExecutingAssembly().GetName().Version + ", with Windows: " + withWindows);
            _tell(5, "Розпаковую файли");
            Directory.CreateDirectory(_root);
            Delete(Fresh);
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip") ?? throw new InvalidOperationException("Інсталятор неповний, завантажте його ще раз."))
                Unpack(payload);

            _tell(70, "Закриваю стару версію");
            StopProgram();
            _tell(78, "Замінюю файли");
            Delete(Old);
            bool hadOld = Directory.Exists(App);
            if (hadOld) Move(App, Old);
            try
            {
                Move(Fresh, App);
                _tell(85, "Налаштовую запуск");
                if (Run(Exe, "--register " + withWindows) != 0) throw new InvalidOperationException("Windows не створила завдання для запуску.");
                MakeShortcut();
                AddToList();
                _tell(92, "Запускаю");
                Start(show);
                if (!IsAlive()) throw new InvalidOperationException("Нова версія не запустилася.");
            }
            catch (Exception ex) when (hadOld)
            {
                Log("failed: " + ex.Message + "; the old version comes back");
                _tell(95, "Повертаю попередню версію");
                StopProgram();
                Delete(App);
                Move(Old, App);
                Run(Exe, "--register keep");
                AddToList();
                Start(show);
                throw new InvalidOperationException(ex.Message + " Повернуто попередню версію.", ex);
            }
            // Leftovers of the time when the program was a single file.
            Delete(Old);
            foreach (var file in new[] { Name + ".exe", Name + ".exe.new" }) try { File.Delete(Path.Combine(_root, file)); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            _tell(100, "Готово");
            Log("done");
        }

        private void Unpack(Stream payload)
        {
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                int done = 0;
                foreach (var entry in zip.Entries)
                {
                    done++;
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    bool isProgram = entry.FullName.StartsWith("app/", StringComparison.Ordinal);
                    string target = Path.GetFullPath(isProgram ? Path.Combine(Fresh, entry.FullName.Substring(4)) : Path.Combine(_root, entry.FullName));
                    if (!target.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                    _tell(5 + done * 63 / zip.Entries.Count, "Розпаковую файли");
                }
            }
            if (!File.Exists(Path.Combine(Fresh, Name + ".exe"))) throw new InvalidDataException("Інсталятор неповний, завантажте його ще раз.");
        }

        // ===== Remove =====

        public void Uninstall(bool withSettings)
        {
            Log("uninstall, settings: " + withSettings);
            _tell(10, "Закриваю програму");
            StopProgram();
            _tell(35, "Повертаю вентилятори ноутбуку");
            if (IsInstalled) Log("fans given back: " + (Run(Exe, "--give-back") == 0) + ", tasks removed: " + (Run(Exe, "--unregister") == 0));
            _tell(60, "Видаляю файли");
            try { File.Delete(Shortcut); } catch (IOException) { }
            Delete(App); Delete(Old); Delete(Fresh); Delete(Path.Combine(_root, "update"));
            if (withSettings) Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name));
            using (var all = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)) all.DeleteSubKeyTree(Listed, throwOnMissingSubKey: false);
            _tell(100, "Готово");
            // This program lies in the folder itself, so Windows removes the rest when it has ended.
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 4 127.0.0.1 >nul & rd /s /q \"" + _root + "\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory })?.Dispose();
        }

        // ===== The program =====

        private static Process[] Running()
        {
            int self;
            using (var current = Process.GetCurrentProcess()) self = current.Id;
            var found = new List<Process>();
            foreach (var p in Process.GetProcessesByName(Name))
            {
                if (p.Id == self) p.Dispose();
                else found.Add(p);
            }
            return found.ToArray();
        }

        private static bool HasRunning()
        {
            var running = Running();
            foreach (var p in running) p.Dispose();
            return running.Length > 0;
        }

        /// <summary>First asked, so it gives the sound and the lights back; ended by force only when it does not listen.</summary>
        private static void StopProgram()
        {
            bool isAsked = false;
            int tries = 0;
            try { if (EventWaitHandle.TryOpenExisting(ExitSignal, out var exit)) using (exit) isAsked = exit.Set(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) { }
            for (int i = 0; i < (isAsked ? 60 : 4) && HasRunning(); i++) Thread.Sleep(200);
            // The oldest is the program itself. Its helper starts later and puts the sound back when the program is gone, so it gets time for that.
            for (var left = Running(); left.Length > 0; left = Running())
            {
                try
                {
                    var first = left.OrderBy(StartOf).First();
                    try { first.Kill(); first.WaitForExit(5000); } catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }
                }
                finally { foreach (var p in left) p.Dispose(); }
                if (!isAsked) for (int i = 0; i < 25 && HasRunning(); i++) Thread.Sleep(200);
                if (++tries > 8) throw new InvalidOperationException("Програма не закривається. Закрийте її й спробуйте ще раз.");
            }
        }

        private static DateTime StartOf(Process p)
        {
            try { return p.StartTime; } catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { return DateTime.MaxValue; }
        }

        private void Start(bool show) => Process.Start(new ProcessStartInfo(Exe, show ? "--show" : "--minimized") { UseShellExecute = false, WorkingDirectory = App })?.Dispose();

        private static bool IsAlive()
        {
            for (int i = 0; i < 120; i++)
            {
                Thread.Sleep(250);
                try
                {
                    if (!EventWaitHandle.TryOpenExisting(ShowSignal, out var show)) continue;
                    show.Dispose();
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) { continue; }
                // It has made its window; one that falls over at once does so now.
                Thread.Sleep(3000);
                return HasRunning();
            }
            return false;
        }

        private static int Run(string file, string arguments)
        {
            using (var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (p == null) return -1;
                if (p.WaitForExit(40000)) return p.ExitCode;
                try { p.Kill(); } catch (InvalidOperationException) { }
                return -1;
            }
        }

        // ===== Windows =====

        private void MakeShortcut()
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(Shortcut);
            link.TargetPath = Exe;
            link.WorkingDirectory = App;
            link.Description = "Вентилятори, підсвітка, звук і пристрої";
            link.Save();
        }

        private void AddToList()
        {
            string version = FileVersionInfo.GetVersionInfo(Exe).ProductVersion ?? "";
            long size = new DirectoryInfo(App).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            using (var all = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = all.CreateSubKey(Listed))
            {
                key.SetValue("DisplayName", Name);
                key.SetValue("DisplayVersion", version);
                key.SetValue("Publisher", Name);
                key.SetValue("DisplayIcon", Exe);
                key.SetValue("InstallLocation", _root);
                key.SetValue("UninstallString", "\"" + Remover + "\"");
                key.SetValue("QuietUninstallString", "\"" + Remover + "\" /quiet");
                key.SetValue("URLInfoAbout", "https://github.com/Validolio11/OmniControl");
                key.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        // ===== Files =====

        /// <summary>An antivirus often looks at files that have just appeared, so everything is tried for a while.</summary>
        private static void Patiently(Action action)
        {
            for (int i = 0; ; i++)
                try { action(); return; }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && i < 40) { Thread.Sleep(250); }
        }
        private static void Move(string from, string to) => Patiently(() => Directory.Move(from, to));
        private static void Delete(string folder) => Patiently(() => { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); });

        public void Log(string text)
        {
            try { Directory.CreateDirectory(_root); File.AppendAllText(Path.Combine(_root, "setup.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + text + Environment.NewLine); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
