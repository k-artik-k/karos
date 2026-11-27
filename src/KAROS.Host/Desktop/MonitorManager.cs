using KAROS.Host.Win32;

namespace KAROS.Host.Desktop;

public sealed record DisplayDescriptor(
    string DeviceName,
    Rectangle Bounds,
    Rectangle WorkingArea,
    bool IsPrimary,
    uint Dpi,
    double ScaleFactor,
    ScreenOrientation Orientation);

/// <summary>
/// Tracks display geometry, DPI scaling, resolution changes, and monitor metadata.
/// V1 targets the primary display while maintaining full display enumeration for multi-monitor expansion.
/// </summary>
public sealed class MonitorManager
{
    public IReadOnlyList<DisplayDescriptor> GetAllDisplays()
    {
        var list = new List<DisplayDescriptor>();
        foreach (var screen in Screen.AllScreens)
        {
            uint dpi = 96;
            try
            {
                var hMon = NativeMethods.FindWindow("Progman", null);
                if (hMon != IntPtr.Zero)
                {
                    var d = NativeMethods.GetDpiForWindow(hMon);
                    if (d >= 96) dpi = d;
                }
            }
            catch
            {
                // Fallback to 96 DPI if unavailable
            }

            var orientation = screen.Bounds.Height > screen.Bounds.Width
                ? ScreenOrientation.Angle90
                : ScreenOrientation.Angle0;

            list.Add(new DisplayDescriptor(
                screen.DeviceName,
                screen.Bounds,
                screen.WorkingArea,
                screen.Primary,
                dpi,
                dpi / 96.0,
                orientation));
        }
        return list;
    }

    public DisplayDescriptor GetPrimaryDisplay()
    {
        var all = GetAllDisplays();
        return all.FirstOrDefault(d => d.IsPrimary)
            ?? all.FirstOrDefault()
            ?? new DisplayDescriptor("PRIMARY", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), true, 96, 1.0, ScreenOrientation.Angle0);
    }

    public static Rectangle ClampWindowToScreen(Rectangle requested, Screen targetScreen)
    {
        var area = targetScreen.WorkingArea;
        int width = Math.Clamp(requested.Width, 420, Math.Max(420, area.Width));
        int height = Math.Clamp(requested.Height, 260, Math.Max(260, area.Height));
        int x = Math.Clamp(requested.Left, area.Left, Math.Max(area.Left, area.Right - width));
        int y = Math.Clamp(requested.Top, area.Top, Math.Max(area.Top, area.Bottom - height));
        return new Rectangle(x, y, width, height);
    }
}
