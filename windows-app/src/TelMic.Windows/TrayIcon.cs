using System.Drawing;
using System.Windows.Forms;

namespace TelMic.Windows;

/// <summary>Ikona w zasobniku systemowym z menu po polsku.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _muteItem;
    private readonly ToolStripMenuItem _alwaysItem;

    public event Action? OpenRequested;
    public event Action? ToggleMuteRequested;
    public event Action? ToggleAlwaysRequested;
    public event Action? WizardRequested;
    public event Action? DiagnosticsRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        System.Drawing.Icon? appIcon = null;
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath)) appIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
        }
        catch (Exception) { }
        _icon = new NotifyIcon
        {
            Icon = appIcon ?? SystemIcons.Application,
            Text = "TelMic — mikrofon z telefonu",
            Visible = true,
        };
        var menu = new ContextMenuStrip();
        _muteItem = new ToolStripMenuItem("Wycisz (Ctrl+Alt+M)", null, (_, _) => ToggleMuteRequested?.Invoke()) { ShortcutKeys = 0 };
        _alwaysItem = new ToolStripMenuItem("Zawsze nadawaj") { CheckOnClick = false };
        _alwaysItem.Click += (_, _) => ToggleAlwaysRequested?.Invoke();
        menu.Items.Add("Otwórz TelMic", null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(_muteItem);
        menu.Items.Add(_alwaysItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Kreator pierwszego uruchomienia", null, (_, _) => WizardRequested?.Invoke());
        menu.Items.Add("Eksportuj diagnostykę…", null, (_, _) => DiagnosticsRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Zakończ", null, (_, _) => ExitRequested?.Invoke());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void Refresh(bool muted, bool alwaysTransmit)
    {
        _muteItem.Text = muted ? "Odcisz (Ctrl+Alt+M)" : "Wycisz (Ctrl+Alt+M)";
        _alwaysItem.Checked = alwaysTransmit;
        _icon.Text = muted ? "TelMic — WYCISZONY" : "TelMic — mikrofon z telefonu";
    }

    public void ShowBalloon(string title, string text)
    {
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = text;
        _icon.ShowBalloonTip(4000);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
