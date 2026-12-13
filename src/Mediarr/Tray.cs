using System.Drawing;
using WF = System.Windows.Forms;

namespace Mediarr;

/// <summary>Tray icon: keeps Mediarr (and its web server) running when the window is closed.</summary>
public sealed class Tray : IDisposable
{
    readonly WF.NotifyIcon _icon;
    bool _hinted;

    public Tray(Action open, Action openBrowser, Action refresh, Action exit)
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Open Blockbustarr", null, (_, _) => open());
        menu.Items.Add("Open in browser", null, (_, _) => openBrowser());
        menu.Items.Add("Refresh now", null, (_, _) => refresh());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
        menu.Items[0].Font = new Font(menu.Items[0].Font, FontStyle.Bold);
        _icon = new WF.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Blockbustarr",
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) open(); };
    }

    static Icon LoadIcon()
    {
        try
        {
            var s = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Blockbustarr.ico"))?.Stream;
            if (s != null) return new Icon(s, WF.SystemInformation.SmallIconSize);
        }
        catch { }
        return Icon.ExtractAssociatedIcon(App.ExePath) ?? SystemIcons.Application;
    }

    public void FirstHideHint()
    {
        if (_hinted) return;
        _hinted = true;
        _icon.ShowBalloonTip(4000, "Blockbustarr is still running", "Other computers can keep using it. Right-click the tray icon to exit.", WF.ToolTipIcon.None);
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
}
