using KAROS.Core.Commands;
using KAROS.Core.Models;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Core.Tasks;
using KAROS.Host.Desktop;
using KAROS.Host.Diagnostics;
using KAROS.Host.Hotkeys;
using KAROS.Host.Power;
using KAROS.Host.Services;
using KAROS.Host.Startup;
using KAROS.Host.Taskbar;
using KAROS.Host.WebView;
using KAROS.Host.Windows;

namespace KAROS.IntegrationTests;

public class HostIntegrationTests
{
    [Fact]
    public void GlobalHotkeyManager_RejectsUnmodifiedSpaceAndParsesCtrlSpace()
    {
        Assert.False(GlobalHotkeyManager.TryParseShortcut("Space", out _, out _, out _, out var err));
        Assert.Contains("modifier", err, StringComparison.OrdinalIgnoreCase);

        Assert.True(GlobalHotkeyManager.TryParseShortcut("ctrl+space", out uint mods, out uint vk, out string norm, out _));
        Assert.Equal("Ctrl+Space", norm);
        Assert.NotEqual(0u, mods);
        Assert.Equal((uint)Keys.Space, vk);
    }

    [Fact]
    public void MonitorManager_EnumeratesPrimaryDisplayAndClampsBounds()
    {
        var mgr = new MonitorManager();
        var primary = mgr.GetPrimaryDisplay();
        Assert.True(primary.Bounds.Width > 0);
        Assert.True(primary.Bounds.Height > 0);
        Assert.True(primary.ScaleFactor >= 1.0);

        var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        var clamped = MonitorManager.ClampWindowToScreen(new Rectangle(-5000, -5000, 800, 500), screen);
        Assert.True(clamped.Left >= screen.WorkingArea.Left);
        Assert.True(clamped.Top >= screen.WorkingArea.Top);
    }

    [Fact]
    public void WindowsDesktopBackend_HandlesAttachmentCheckSafelyWithoutCrashing()
    {
        var backend = new WindowsDesktopBackend();
        var topo = backend.InspectTopology();
        Assert.False(string.IsNullOrWhiteSpace(topo.TopologyName));
        Assert.False(string.IsNullOrWhiteSpace(topo.Diagnostic));

        // Attaching an invalid HWND must fail gracefully and never throw
        var status = backend.Attach(IntPtr.Zero, new Rectangle(0, 0, 1920, 1080));
        Assert.False(status.IsAttached);
    }

    [Fact]
    public void TaskbarAutoHideController_CrashSnapshotExistsAndCleansUpSafely()
    {
        var root = Path.Combine(Path.GetTempPath(), $"karos_tb_test_{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(root);
            var logger = new CrashLogger(paths);
            var controller = new TaskbarAutoHideController(paths, logger);
            Assert.False(controller.RecoverFromCrashIfNeeded());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void TerminalAndSettingsForms_ConstructAndApplySettingsCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"karos_ui_test_{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(root);
            var logger = new CrashLogger(paths);
            var store = new SettingsStore(paths);
            using var repo = new TaskRepository(paths);
            var assets = new WallpaperAssetService(paths);
            var monitor = new MonitorManager();
            var backend = new WindowsDesktopBackend();

            using var wallpaper = new WallpaperForm(paths, backend, monitor, logger, safeMode: true);
            using var controller = new KarosRuntimeController(paths, store, repo, assets, monitor, logger, wallpaper, null);
            var reg = BuiltInCommands.CreateDefaultRegistry();
            var env = new RuntimeCommandEnvironment(controller, new WindowsShellActions());

            using var terminal = new TerminalForm(controller, reg, env, monitor);
            terminal.ApplyTheme();
            Assert.Equal("KAROS Command Prompt", terminal.Text);
            using (var bmp = new Bitmap(terminal.Width, terminal.Height))
            {
                terminal.DrawToBitmap(bmp, new Rectangle(Point.Empty, terminal.Size));
            }

            controller.UpdateSettings(s =>
            {
                s.Widgets.ShowWidgets = false;
                s.Widgets.ShowClock = false;
            });
            Assert.False(controller.Settings.Widgets.ShowWidgets);
            Assert.False(controller.Settings.Widgets.ShowClock);

            using var hk = new GlobalHotkeyManager();
            var tb = new TaskbarAutoHideController(paths, logger);
            var startup = new StartupManager(logger);
            using var suspension = new SuspensionMonitor(() => controller.Settings.Performance, monitor, logger);
            using var settings = new SettingsForm(paths, controller, wallpaper, hk, tb, startup, suspension);
            Assert.Equal("KAROS Control Panel", settings.Text);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
