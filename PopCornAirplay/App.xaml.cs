using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace PopCornAirplay;

public partial class App : Application
{
    // Keep this name stable across releases and installation directories.
    private const string InstanceMutex = @"Local\PopCornAirplay.Receiver.Singleton.v1";
    private Mutex? mutex;
    private Mutex? previousMutex;
    private bool ownsPreviousMutex;
    private bool ownsMutex;
    private DispatcherTimer? monitor;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        mutex = new Mutex(false, InstanceMutex);
        try { ownsMutex = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex)
        {
            ActivateExisting();
            Shutdown();
            return;
        }
        previousMutex = new Mutex(false, $@"Local\{ProductIdentity.PreviousName}.Receiver.Singleton.v1");
        try { ownsPreviousMutex = previousMutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsPreviousMutex = true; }
        if (!ownsPreviousMutex || FindLegacy() || FindOrphanReceiver())
        {
            MessageBox.Show("Another PopCornAirplay version or receiver is running. Close it before starting this version.",
                "PopCornAirplay", MessageBoxButton.OK, MessageBoxImage.Information);
            ActivateExisting();
            Shutdown();
            return;
        }
        try {
            ProductIdentity.MigrateProfile(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            MessageBox.Show("Could not move the previous settings and lyrics. Close the older app and try again.\n" + ex.Message,
                ProductIdentity.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
        monitor = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        monitor.Tick += (_, _) =>
        {
            if (!FindLegacy()) return;
            monitor?.Stop();
            (MainWindow as MainWindow)?.StopForConflictingVersion();
            MessageBox.Show("An older PopCornAirplay version was opened. This version will close to avoid a network conflict.",
                "PopCornAirplay", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
        };
        monitor.Start();
    }

    private static IEnumerable<Process> OtherPopCornAirplayProcesses()
    {
        using var current = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(ProductIdentity.Name)
                     .Concat(Process.GetProcessesByName(ProductIdentity.PreviousName)))
        {
            bool keep = false;
            try
            {
                keep = process.Id != current.Id && process.SessionId == current.SessionId;
            }
            catch (InvalidOperationException) { }
            if (keep) yield return process;
            else process.Dispose();
        }
    }

    private static bool FindLegacy()
    {
        bool found = false;
        foreach (var process in OtherPopCornAirplayProcesses())
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path == null) continue;
                    var version = FileVersionInfo.GetVersionInfo(path);
                    if (string.Equals(version.ProductName, ProductIdentity.PreviousName, StringComparison.OrdinalIgnoreCase))
                        found = true;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
            }
        }
        return found;
    }

    private static bool FindOrphanReceiver()
    {
        using var current = Process.GetCurrentProcess();
        bool found = false;
        foreach (var process in Process.GetProcessesByName("uxplay"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != current.SessionId) continue;
                    var path = process.MainModule?.FileName;
                    var media = path == null ? null : Path.GetDirectoryName(path);
                    var app = media == null ? null : Directory.GetParent(media)?.FullName;
                    if (media != null && Path.GetFileName(media).Equals("media", StringComparison.OrdinalIgnoreCase)
                        && app != null && (File.Exists(Path.Combine(app, ProductIdentity.Name + ".exe"))
                            || File.Exists(Path.Combine(app, ProductIdentity.PreviousName + ".exe")))) found = true;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
            }
        }
        return found;
    }

    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    private static void ActivateExisting()
    {
        foreach (var process in OtherPopCornAirplayProcesses())
        {
            using (process)
            {
                try
                {
                    var hwnd = process.MainWindowHandle;
                    if (hwnd == IntPtr.Zero) continue;
                    ShowWindowAsync(hwnd, 9);
                    if (SetForegroundWindow(hwnd)) return;
                }
                catch (InvalidOperationException) { }
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        monitor?.Stop();
        if (ownsPreviousMutex) previousMutex?.ReleaseMutex();
        previousMutex?.Dispose();
        if (ownsMutex) mutex?.ReleaseMutex();
        mutex?.Dispose();
        base.OnExit(e);
    }
}
