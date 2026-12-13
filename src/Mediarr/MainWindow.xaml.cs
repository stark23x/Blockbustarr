using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Mediarr;

/// <summary>The desktop window: a WebView2 showing the same pages as the browser, signed in with a one-time local token.</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var s = App.Settings.Current;
        Width = Math.Clamp(s.WindowWidth, 720, SystemParameters.VirtualScreenWidth);
        Height = Math.Clamp(s.WindowHeight, 480, SystemParameters.VirtualScreenHeight);
        ApplyTheme(IsDark(s.DesktopTheme));
        SourceInitialized += (_, _) => ApplyTheme(IsDark(App.Settings.Current.DesktopTheme));
        Loaded += async (_, _) => await InitWeb();
    }

    static bool WindowsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }
    static bool IsDark(string pref) => pref == "Dark" || (pref != "Light" && WindowsDark());

    async Task InitWeb()
    {
        try
        {
            // WebView2 data lives in %LOCALAPPDATA% (Program Files isn't writable).
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(App.LocalFolder, "WebView2"));
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException || ex.InnerException is WebView2RuntimeNotFoundException)
        {
            Web.Visibility = Visibility.Collapsed; Fallback.Visibility = Visibility.Visible;
            Fallback.Text = "Blockbustarr needs the Microsoft Edge WebView2 Runtime, which comes with Windows 11.\n\n" +
                            "Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and reopen Blockbustarr. " +
                            "Meanwhile you can use Blockbustarr in your browser from the tray icon (Open in browser).";
            return;
        }
        var cw = Web.CoreWebView2;
        cw.Settings.AreDevToolsEnabled = false;
        cw.Settings.IsStatusBarEnabled = false;
        cw.Settings.AreBrowserAcceleratorKeysEnabled = true;
        cw.Settings.IsPasswordAutosaveEnabled = false;
        cw.Settings.IsGeneralAutofillEnabled = false;
        var local = App.Server.LocalBaseUrl;

        // Stay on Mediarr's own pages; anything else opens in the normal browser.
        cw.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(local + "/", StringComparison.OrdinalIgnoreCase) && e.Uri != local)
            {
                e.Cancel = true;
                WinBridge.Open(e.Uri);
            }
        };
        cw.NewWindowRequested += (_, e) => { e.Handled = true; WinBridge.Open(e.Uri); };
        cw.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        cw.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "theme" && doc.RootElement.TryGetProperty("dark", out var d))
                    ApplyTheme(d.GetBoolean());
            }
            catch { }
        };
        cw.DocumentTitleChanged += (_, _) => Title = cw.DocumentTitle is { Length: > 0 } t ? t : "Blockbustarr";
        cw.Navigate(App.Server.NewLaunchUrl("/"));
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void ApplyTheme(bool dark)
    {
        var bg = dark ? Color.FromRgb(0x11, 0x13, 0x17) : Color.FromRgb(0xF3, 0xF5, 0xF9);
        Background = new SolidColorBrush(bg);
        Fallback.Foreground = new SolidColorBrush(dark ? Colors.White : Colors.Black);
        try { Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B); } catch { }
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = dark ? 1 : 0;
        try { DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch { }   // dark title bar (Windows 10 20H1+ / 11)
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal)
            try { App.Settings.Update(s => { s.WindowWidth = Width; s.WindowHeight = Height; }); } catch { }
        if (!App.Exiting && App.Settings.Current.KeepInTray)
        {
            e.Cancel = true;
            Hide();
            ((App)Application.Current).HiddenToTray();
            return;
        }
        base.OnClosing(e);
        if (!App.Exiting) Dispatcher.BeginInvoke(() => ((App)Application.Current).ExitApp());
    }
}
