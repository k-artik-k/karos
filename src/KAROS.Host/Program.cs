using KAROS.Core.Commands;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Core.Tasks;
using KAROS.Host.Desktop;
using KAROS.Host.Diagnostics;
using KAROS.Host.Hotkeys;
using KAROS.Host.Input;
using KAROS.Host.Power;
using KAROS.Host.Services;
using KAROS.Host.Startup;
using KAROS.Host.Taskbar;
using KAROS.Host.WebView;
using KAROS.Host.Windows;

namespace KAROS.Host;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--benchmark", StringComparison.OrdinalIgnoreCase) ||
                          a.Equals("--check-desktop", StringComparison.OrdinalIgnoreCase) ||
                          a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase)))
        {
            if (!Console.IsOutputRedirected)
            {
                AttachConsole(-1);
            }
        }

        ApplicationConfiguration.Initialize();

        var paths = new AppPaths();
        paths.EnsureDirectoriesExist();
        var logger = new CrashLogger(paths);
        var taskbarController = new TaskbarAutoHideController(paths, logger);

        if (args.Contains("--benchmark", StringComparer.OrdinalIgnoreCase))
        {
            return PerformanceBenchmarkRunner.Run();
        }

        if (args.Contains("--restore-taskbar", StringComparer.OrdinalIgnoreCase))
        {
            bool recovered = taskbarController.RecoverFromCrashIfNeeded();
            taskbarController.RestoreOriginalState();
            Console.WriteLine(recovered
                ? "Recovered and restored original Windows taskbar state."
                : "Taskbar state verified / restored.");
            return 0;
        }

        if (args.Contains("--check-desktop", StringComparer.OrdinalIgnoreCase))
        {
            var backend = new WindowsDesktopBackend();
            var topo = backend.InspectTopology();
            Console.WriteLine($"FoundDesktop={topo.FoundDesktop}");
            Console.WriteLine($"Topology={topo.TopologyName}");
            Console.WriteLine($"Progman=0x{topo.ProgmanHwnd.ToInt64():X}");
            Console.WriteLine($"DefView=0x{topo.DefViewHwnd.ToInt64():X}");
            Console.WriteLine($"SysListView32=0x{topo.ShellListViewHwnd.ToInt64():X}");
            Console.WriteLine($"TargetParent=0x{topo.TargetParentHwnd.ToInt64():X}");
            Console.WriteLine($"Diagnostic={topo.Diagnostic}");
            return topo.FoundDesktop ? 0 : 2;
        }

        bool safeMode = args.Contains("--safe", StringComparer.OrdinalIgnoreCase);

        using var singleInstance = new SingleInstanceGuard();
        if (!singleInstance.IsPrimaryInstance)
        {
            SingleInstanceGuard.SignalExistingInstance("open-terminal");
            return 0;
        }

        // Recover taskbar if previous KAROS session terminated unexpectedly
        taskbarController.RecoverFromCrashIfNeeded();

        Application.ThreadException += (_, exArgs) =>
        {
            logger.Error("UI ThreadException", exArgs.Exception);
            taskbarController.RestoreOriginalState();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            logger.Error("UnhandledException", exArgs.ExceptionObject as Exception);
            taskbarController.RestoreOriginalState();
        };

        var settingsStore = new SettingsStore(paths);
        using var taskRepo = new TaskRepository(paths);
        var assetService = new WallpaperAssetService(paths);
        var desktopBackend = new WindowsDesktopBackend();
        var monitorManager = new MonitorManager();
        var startupManager = new StartupManager(logger);

        using var wallpaperForm = new WallpaperForm(paths, desktopBackend, monitorManager, logger, safeMode);
        WidgetInputOverlay? inputOverlay = safeMode ? null : new WidgetInputOverlay(monitorManager.GetPrimaryDisplay().Bounds);

        using var controller = new KarosRuntimeController(
            paths,
            settingsStore,
            taskRepo,
            assetService,
            monitorManager,
            logger,
            wallpaperForm,
            inputOverlay);

        var commandRegistry = BuiltInCommands.CreateDefaultRegistry();
        var shellActions = new WindowsShellActions(() => taskbarController.RestoreOriginalState());
        var commandEnv = new RuntimeCommandEnvironment(controller, shellActions);

        using var hotkeyManager = new GlobalHotkeyManager();
        using var suspensionMonitor = new SuspensionMonitor(() => controller.Settings.Performance, monitorManager, logger);

        TerminalForm? terminalForm = null;
        SettingsForm? settingsForm = null;

        void SyncBlurState()
        {
            bool terminalVisible = terminalForm is { IsDisposed: false, Visible: true };
            wallpaperForm.SetTerminalBlur(terminalVisible && controller.Settings.Terminal.BlurWallpaperBehindTerminal);
        }

        void OpenOrToggleTerminal(bool toggle)
        {
            if (terminalForm is null || terminalForm.IsDisposed)
            {
                terminalForm = new TerminalForm(controller, commandRegistry, commandEnv, monitorManager);
                terminalForm.BlurActiveChanged += _ => SyncBlurState();
                terminalForm.SettingsRequested += OpenSettings;
                terminalForm.QuitApplicationRequested += () => Application.Exit();
                terminalForm.FormClosed += (_, _) =>
                {
                    terminalForm = null;
                    wallpaperForm.SetTerminalBlur(false);
                };
                terminalForm.OpenAndFocus();
                SyncBlurState();
                suspensionMonitor.RegisterOwnWindow(terminalForm.Handle);
                return;
            }

            if (toggle)
            {
                terminalForm.ToggleTerminal();
            }
            else
            {
                terminalForm.OpenAndFocus();
            }
            SyncBlurState();
        }

        void OpenSettings()
        {
            if (settingsForm is null || settingsForm.IsDisposed)
            {
                settingsForm = new SettingsForm(
                    paths,
                    controller,
                    wallpaperForm,
                    hotkeyManager,
                    taskbarController,
                    startupManager,
                    suspensionMonitor);
                settingsForm.TerminalThemeRefreshRequested += () => terminalForm?.ApplyTheme();
                settingsForm.QuitRequested += () => Application.Exit();
                settingsForm.FormClosed += (_, _) => settingsForm = null;
                settingsForm.Show();
                suspensionMonitor.RegisterOwnWindow(settingsForm.Handle);
            }
            else
            {
                settingsForm.BringToFront();
                settingsForm.Activate();
            }
        }

        using var doubleClickDetector = new DesktopDoubleClickDetector(
            wallpaperForm,
            () => inputOverlay?.InteractiveScreenRects ?? [],
            () => !safeMode && controller.Settings.Windows.OpenTerminalOnEmptyDesktopDoubleClick,
            () => OpenOrToggleTerminal(toggle: false),
            logger);

        using var tray = new TrayController(
            controller,
            openTerminal: () => OpenOrToggleTerminal(toggle: false),
            openSettings: OpenSettings,
            reattachDesktop: () => wallpaperForm.VerifyDesktopAttachmentHealth(),
            exitApp: () => Application.Exit());

        hotkeyManager.HotkeyPressed += () => OpenOrToggleTerminal(toggle: true);

        suspensionMonitor.StateChanged += state =>
        {
            wallpaperForm.SetSuspended(state.IsSuspended, state.Reason);
            if (!state.IsSuspended)
            {
                SyncBlurState();
            }
            if (inputOverlay is not null)
            {
                if (state.IsSuspended) inputOverlay.Hide();
                else if (!inputOverlay.Visible) inputOverlay.Show();
            }
        };

        singleInstance.StartListening(cmd =>
        {
            if (cmd == "open-terminal" && !wallpaperForm.IsDisposed)
            {
                wallpaperForm.BeginInvoke(() => OpenOrToggleTerminal(toggle: false));
            }
        });

        wallpaperForm.Shown += (_, _) =>
        {
            suspensionMonitor.RegisterOwnWindow(wallpaperForm.Handle);

            if (inputOverlay is not null)
            {
                inputOverlay.Show();
                suspensionMonitor.RegisterOwnWindow(inputOverlay.Handle);
            }

            if (!safeMode && controller.Settings.Windows.AutoHideTaskbar)
            {
                taskbarController.ApplyPreference(true);
            }

            var hkResult = hotkeyManager.Register(controller.Settings.Terminal.Hotkey);
            if (!hkResult.Success)
            {
                logger.Warn(hkResult.ErrorMessage);
                tray.ShowWarningBalloon("KAROS Shortcut Conflict", hkResult.ErrorMessage);
            }

            if (!safeMode)
            {
                doubleClickDetector.Start();
            }
        };

        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) =>
        {
            taskbarController.RestoreOriginalState();
        };

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
        {
            if (wallpaperForm.IsDisposed) return;
            wallpaperForm.BeginInvoke(() =>
            {
                wallpaperForm.UpdateDisplayBounds();
                inputOverlay?.UpdateDisplayBounds(monitorManager.GetPrimaryDisplay().Bounds);
            });
        };

        Application.ApplicationExit += (_, _) =>
        {
            taskbarController.RestoreOriginalState();
            inputOverlay?.Close();
            inputOverlay?.Dispose();
        };

        try
        {
            Application.Run(wallpaperForm);
        }
        finally
        {
            taskbarController.RestoreOriginalState();
            terminalForm?.Close();
            settingsForm?.Close();
        }

        return 0;
    }
}
