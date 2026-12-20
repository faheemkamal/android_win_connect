using System.Drawing;
using System.Windows.Forms;
using PhoneBridge.App.Infrastructure;

namespace PhoneBridge.App.Services;

/// <summary>The notification-area icon. PhoneBridge keeps running here when its window is closed.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    public TrayIcon(Action open, Action dial, Action messages, Action addPhone, Action exit)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open PhoneBridge", null, (_, _) => open());
        menu.Items.Add("Call…", null, (_, _) => dial());
        menu.Items.Add("Messages", null, (_, _) => messages());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Add phone…", null, (_, _) => addPhone());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());

        string iconPath = Path.Combine(AppPaths.AppDirectory, "Assets", "PhoneBridge.ico");
        _icon = new NotifyIcon
        {
            Icon = File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Application,
            Text = "PhoneBridge",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) open();
        };
    }

    public void SetStatus(string text)
    {
        // NotifyIcon.Text is limited to 127 characters.
        _icon.Text = text.Length > 120 ? text[..120] + "…" : text;
    }

    public void ShowBalloon(string title, string text) => _icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
