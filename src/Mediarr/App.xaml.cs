using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Mediarr.Core;

namespace Mediarr;

public partial class App : Application
{
    public static string RoamingFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blockbustarr");
    public static string LocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blockbustarr");
    static string OldRoaming => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mediarr");
    static string OldLocal => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mediarr");
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Blockbustarr.exe");

    public static SettingsStore Settings { get; private set; } = null!;
    public static MediarrServer Server { get; private set; } = null!;
    public static Refresher Refresher { get; private set; } = null!;
    public static Log Log { get; private set; } = null!;
    public static bool Exiting { get; set; }

    static Mutex? _single;
    static EventWaitHandle? _showSignal;
    MainWindow? _main;
    Tray? _tray;

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog(e.ExceptionObject as Exception);
    }

    /// <summary>2.0.0: Mediarr became Blockbustarr. Move the old data folders (settings, keys, library, sign-ins, WebView2)
    /// across the first time, and swap the old "start with Windows" entry. Saved keys are encrypted for the Windows
    /// account, not the folder, so they keep working.</summary>
    static void MigrateFromMediarr()
    {
        foreach (var (from, to) in new[] { (OldRoaming, RoamingFolder), (OldLocal, LocalFolder) })
        {
            try
            {
                if (Directory.Exists(to) || !Directory.Exists(from)) continue;
                try { Directory.Move(from, to); }
                catch { CopyDir(from, to); }
            }
            catch { }
        }
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (k?.GetValue("Mediarr") != null) { k.DeleteValue("Mediarr", false); k.SetValue("Blockbustarr", $"\"{ExePath}\" --tray"); }
        }
        catch { }
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) { try { File.Copy(f, Path.Combine(to, Path.GetFileName(f)), false); } catch { } }
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Run by the installer (as admin) — no UI.
        if (e.Args.Contains("--add-firewall-rule")) { Environment.Exit(Firewall.AddRule(ExePath) ? 0 : 1); return; }
        if (e.Args.Contains("--remove-firewall-rule")) { Firewall.RemoveRule(ExePath); Environment.Exit(0); return; }

        // One copy at a time; a second launch just brings the window forward.
        _single = new Mutex(true, @"Local\Blockbustarr23x.Single", out bool first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Blockbustarr23x.Show");
        if (!first) { _showSignal.Set(); Environment.Exit(0); return; }
        new Thread(() => { while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowMain); }) { IsBackground = true }.Start();

        MigrateFromMediarr();
        try
        {
            Settings = new SettingsStore(RoamingFolder, new DpapiProtector());
            Settings.TryImportFromNfoForge(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NFOForge23x", "settings.json"));
            Log = new Log(LocalFolder);
            var lib = new LibraryStore(LocalFolder);
            var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AutomaticDecompression = System.Net.DecompressionMethods.All })
            { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Blockbustarr/" + MediarrServer.Version);
            Refresher = new Refresher(Settings, lib, http, Log);
            Server = new MediarrServer(Settings, lib, Refresher, new CertManager(Settings, Log), Log, new WinBridge(), http, LocalFolder);
            await Server.StartAsync();
            Log.Write($"Blockbustarr {MediarrServer.Version} started");
        }
        catch (Exception ex)
        {
            CrashLog(ex);
            MessageBox.Show("Blockbustarr couldn't start:\n\n" + ex.Message, "Blockbustarr", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.Exit(1);
            return;
        }

        _tray = new Tray(ShowMain, () => WinBridge.Open($"https://localhost:{Settings.Current.Port}/"), () => Refresher.Start(false), ExitApp);
        if (!e.Args.Contains("--tray")) ShowMain();
    }

    public void ShowMain()
    {
        if (_main == null) { _main = new MainWindow(); _main.Closed += (_, _) => _main = null; }
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void HiddenToTray() => _tray?.FirstHideHint();

    public async void ExitApp()
    {
        Exiting = true;
        _main?.Close();
        _tray?.Dispose();
        try { await Server.DisposeAsync(); } catch { }
        Shutdown();
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog(e.Exception);
        MessageBox.Show(e.Exception.Message, "Blockbustarr", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    public static void CrashLog(Exception? ex)
    {
        try { Directory.CreateDirectory(LocalFolder); File.AppendAllText(Path.Combine(LocalFolder, "crash.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}\n\n"); } catch { }
    }
}

/// <summary>Windows Firewall rule: inbound TCP for Mediarr.exe only, Private profile only, local subnet only.</summary>
public static class Firewall
{
    public const string RuleName = "Blockbustarr";
    const string OldRuleName = "Mediarr";   // before 2.0.0

    static int Netsh(string args)
    {
        var p = Process.Start(new ProcessStartInfo("netsh.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.StandardOutput.ReadToEnd(); p.WaitForExit(15000);
        return p.HasExited ? p.ExitCode : -1;
    }

    public static bool AddRule(string exe)
    {
        // Clear old Mediarr rules and any block/allow rules Windows made for this exe, then add ours.
        Netsh($"advfirewall firewall delete rule name=\"{RuleName}\"");
        Netsh($"advfirewall firewall delete rule name=\"{OldRuleName}\"");
        Netsh($"advfirewall firewall delete rule name=all program=\"{exe}\"");
        return Netsh($"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" protocol=TCP profile=private remoteip=localsubnet enable=yes " +
                     "description=\"Lets computers on your home network open Blockbustarr (HTTPS, password required).\"") == 0;
    }

    public static void RemoveRule(string exe)
    {
        Netsh($"advfirewall firewall delete rule name=\"{RuleName}\"");
        Netsh($"advfirewall firewall delete rule name=all program=\"{exe}\"");
    }

    public static bool Exists() => Netsh($"advfirewall firewall show rule name=\"{RuleName}\"") == 0;
}

public sealed class WinBridge : IHostBridge
{
    public string FirewallStatus() { try { return Firewall.Exists() ? "allowed" : "missing"; } catch { return "unknown"; } }

    public async Task<bool> AllowFirewallAsync()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(App.ExePath, "--add-firewall-rule") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }   // UAC prompt cancelled
    }

    public void SetStartWithWindows(bool on)
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (on) k.SetValue("Blockbustarr", $"\"{App.ExePath}\" --tray"); else k.DeleteValue("Blockbustarr", false);
    }

    public void OpenInBrowser(string url) => Open(url);

    public bool OpenFolder(string path)
    {
        try
        {
            if (!System.IO.Directory.Exists(path)) return false;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false });
            return true;
        }
        catch { return false; }
    }

    public bool ShowFile(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return false;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + path }, UseShellExecute = false });
            return true;
        }
        catch { return false; }
    }

    /// <summary>Windows folder picker, shown over the Blockbustarr window.</summary>
    public Task<string?> PickFolderAsync(string? start) =>
        System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose where Blockbustarr saves its backups", UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (!string.IsNullOrWhiteSpace(start) && System.IO.Directory.Exists(start)) dlg.InitialDirectory = start;
            var owner = System.Windows.Application.Current.MainWindow;
            var handle = owner != null ? new System.Windows.Interop.WindowInteropHelper(owner).Handle : IntPtr.Zero;
            var res = handle != IntPtr.Zero ? dlg.ShowDialog(new Win32Owner(handle)) : dlg.ShowDialog();
            return res == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : (string?)null;
        }).Task;

    sealed class Win32Owner : System.Windows.Forms.IWin32Window { public Win32Owner(IntPtr h) => Handle = h; public IntPtr Handle { get; } }

    public static void Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
