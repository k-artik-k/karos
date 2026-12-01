using System.Drawing;
using KAROS.Host.Services;

namespace KAROS.Host.Windows;

/// <summary>
/// Minimal Windows notification area entry for status recovery, Settings access, and safe shutdown.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _icon;

    public TrayController(
        KarosRuntimeController controller,
        Action openTerminal,
        Action openSettings,
        Action reattachDesktop,
        Action exitApp)
    {
        _icon = CreateRetroDosIcon();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Terminal (Ctrl+Space)", null, (_, _) => openTerminal());
        menu.Items.Add("Settings...", null, (_, _) => openSettings());
        var toggleWidgetsItem = new ToolStripMenuItem("Show Desktop Widgets")
        {
            CheckOnClick = false
        };
        toggleWidgetsItem.Click += (_, _) =>
            controller.UpdateSettings(s => s.Widgets.ShowWidgets = !s.Widgets.ShowWidgets);
        menu.Opening += (_, _) =>
            toggleWidgetsItem.Checked = controller.Settings.Widgets.ShowWidgets;
        menu.Items.Add(toggleWidgetsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Reattach Wallpaper Behind Icons", null, (_, _) => reattachDesktop());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Restore Taskbar && Exit KAROS", null, (_, _) => exitApp());

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "KAROS — Desktop Wallpaper Environment",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => openTerminal();
    }

    public void ShowWarningBalloon(string title, string message)
    {
        _notifyIcon.ShowBalloonTip(5000, title, message, ToolTipIcon.Warning);
    }

    private static Icon CreateRetroDosIcon()
    {
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(0x00, 0x00, 0xAA));
        using var border = new Pen(Color.White);
        g.DrawRectangle(border, 0, 0, 15, 15);
        using var font = new Font("Consolas", 9f, FontStyle.Bold);
        g.DrawString("K", font, Brushes.White, 2, 1);
        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
