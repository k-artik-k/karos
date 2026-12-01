using System.Diagnostics;
using KAROS.Core.Models;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Host.Hotkeys;
using KAROS.Host.Power;
using KAROS.Host.Services;
using KAROS.Host.Startup;
using KAROS.Host.Taskbar;
using KAROS.Host.WebView;
using KAROS.Host.Win32;

namespace KAROS.Host.Windows;

/// <summary>
/// DPI-aware Windows 7-styled Control Panel dialog with grid-aligned rows and live updates.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly AppPaths _paths;
    private readonly KarosRuntimeController _controller;
    private readonly WallpaperForm _wallpaperForm;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly TaskbarAutoHideController _taskbarController;
    private readonly StartupManager _startupManager;
    private readonly SuspensionMonitor _suspensionMonitor;

    private readonly Panel _sidebarPanel;
    private readonly Panel _contentScrollHost;
    private readonly List<Button> _navButtons = [];
    private readonly Dictionary<string, Control> _pages = new(StringComparer.Ordinal);
    private string _activeSection = "General";

    private Label? _desktopStatusLabel;
    private Label? _suspensionStatusLabel;
    private Label? _hotkeyStatusLabel;

    public event Action? TerminalThemeRefreshRequested;
    public event Action? QuitRequested;

    public SettingsForm(
        AppPaths paths,
        KarosRuntimeController controller,
        WallpaperForm wallpaperForm,
        GlobalHotkeyManager hotkeyManager,
        TaskbarAutoHideController taskbarController,
        StartupManager startupManager,
        SuspensionMonitor suspensionMonitor)
    {
        _paths = paths;
        _controller = controller;
        _wallpaperForm = wallpaperForm;
        _hotkeyManager = hotkeyManager;
        _taskbarController = taskbarController;
        _startupManager = startupManager;
        _suspensionMonitor = suspensionMonitor;

        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "KAROS Control Panel";
        Size = new Size(840, 580);
        MinimumSize = new Size(740, 500);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0);
        Font = new Font("Segoe UI", 9f);

        // Windows 7 Dialog Top Header (DPI-safe FlowLayoutPanel, zero hardcoded coordinates)
        var header = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.White,
            Padding = new Padding(16, 10, 16, 10)
        };
        header.Paint += (_, e) =>
        {
            using var p = new Pen(Color.FromArgb(0xD5, 0xDF, 0xE5));
            e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var headerStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        var headerTitle = new Label
        {
            Text = "KAROS Settings",
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0x00, 0x33, 0x99),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2)
        };
        var headerSub = new Label
        {
            Text = "Configure desktop wallpaper, Windows 7 widgets, terminal prompt, effects, and shell integration",
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = Color.FromArgb(0x4B, 0x55, 0x63),
            AutoSize = true,
            Margin = Padding.Empty
        };
        headerStack.Controls.Add(headerTitle);
        headerStack.Controls.Add(headerSub);
        header.Controls.Add(headerStack);

        // Windows 7 Bottom Footer
        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0),
            Padding = new Padding(14, 9, 14, 9)
        };
        footer.Paint += (_, e) =>
        {
            using var p = new Pen(Color.FromArgb(0xDF, 0xDF, 0xDF));
            e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
        };

        var closeBtn = CreateWin7Button("Close", 96);
        closeBtn.Dock = DockStyle.Right;
        closeBtn.Click += (_, _) => Close();

        var leftFooter = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        var resetAllBtn = CreateWin7Button("Restore Defaults", 132);
        resetAllBtn.Margin = new Padding(0, 0, 8, 0);
        resetAllBtn.Click += (_, _) =>
        {
            if (MessageBox.Show("Restore all KAROS settings to Windows 7 / DOS defaults?", "KAROS Settings", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                _controller.ResetAllSettingsToDefaults();
                TerminalThemeRefreshRequested?.Invoke();
                BuildAllPages();
                SelectSection(_activeSection);
            }
        };

        var quitBtn = CreateWin7Button("Quit KAROS", 110);
        quitBtn.Click += (_, _) =>
        {
            Close();
            QuitRequested?.Invoke();
        };

        leftFooter.Controls.Add(resetAllBtn);
        leftFooter.Controls.Add(quitBtn);

        footer.Controls.Add(closeBtn);
        footer.Controls.Add(leftFooter);

        // Left Category Sidebar
        _sidebarPanel = new Panel
        {
            Dock = DockStyle.Left,
            Width = 188,
            BackColor = Color.FromArgb(0xF5, 0xF7, 0xFA),
            Padding = new Padding(8, 12, 8, 12)
        };
        _sidebarPanel.Paint += (_, e) =>
        {
            using var p = new Pen(Color.FromArgb(0xD5, 0xDF, 0xE5));
            e.Graphics.DrawLine(p, _sidebarPanel.Width - 1, 0, _sidebarPanel.Width - 1, _sidebarPanel.Height);
        };

        // Main Content Scroll Host
        _contentScrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0),
            AutoScroll = true,
            Padding = new Padding(18, 14, 18, 14)
        };

        var sections = new[]
        {
            "General",
            "Desktop",
            "Widgets",
            "Terminal",
            "App Aliases",
            "Performance",
            "Windows Integration"
        };

        // Add in reverse order because Dock=Top stacks bottom-up or use FlowLayoutPanel
        var navStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent
        };
        foreach (var sec in sections)
        {
            var navBtn = new Button
            {
                Text = sec,
                Tag = sec,
                Width = 170,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 6, 0),
                Margin = new Padding(0, 0, 0, 3),
                Font = new Font("Segoe UI", 9f),
                Cursor = Cursors.Hand
            };
            navBtn.FlatAppearance.BorderSize = 1;
            navBtn.Click += (_, _) => SelectSection(sec);
            _navButtons.Add(navBtn);
            navStack.Controls.Add(navBtn);
        }
        _sidebarPanel.Controls.Add(navStack);

        Controls.Add(_contentScrollHost);
        Controls.Add(_sidebarPanel);
        Controls.Add(footer);
        Controls.Add(header);

        BuildAllPages();
        SelectSection("General");

        _wallpaperForm.AttachmentStatusChanged += OnStatusUpdate;
        _suspensionMonitor.StateChanged += OnSuspensionUpdate;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        NativeMethods.DisableRoundedCorners(Handle);
        RefreshDiagnosticLabels();
    }

    private void SelectSection(string section)
    {
        _activeSection = section;
        foreach (var btn in _navButtons)
        {
            bool active = string.Equals(btn.Tag as string, section, StringComparison.Ordinal);
            btn.BackColor = active ? Color.FromArgb(0xD8, 0xE8, 0xF9) : Color.Transparent;
            btn.ForeColor = active ? Color.FromArgb(0x00, 0x2B, 0x6B) : Color.FromArgb(0x1F, 0x29, 0x37);
            btn.Font = new Font("Segoe UI", 9f, active ? FontStyle.Bold : FontStyle.Regular);
            btn.FlatAppearance.BorderColor = active ? Color.FromArgb(0x7D, 0xA2, 0xCE) : Color.FromArgb(0xF5, 0xF7, 0xFA);
        }

        if (_pages.TryGetValue(section, out var page))
        {
            _contentScrollHost.Controls.Clear();
            _contentScrollHost.Controls.Add(page);
            RefreshDiagnosticLabels();
        }
    }

    private void OnStatusUpdate(DesktopHostStatus _) => BeginInvoke(RefreshDiagnosticLabels);
    private void OnSuspensionUpdate(SuspensionState _) => BeginInvoke(RefreshDiagnosticLabels);

    private void RefreshDiagnosticLabels()
    {
        if (IsDisposed) return;

        if (_desktopStatusLabel is not null)
        {
            var st = _wallpaperForm.CurrentStatus;
            _desktopStatusLabel.Text =
                $"Attached: {st.IsAttached} (SafeMode: {st.SafeMode})\r\n" +
                $"Topology: {st.Topology}\r\n" +
                $"Z-Order Behind Icons: {st.ZOrderVerifiedBehindIcons}\r\n" +
                $"Explorer Restarts Recovered: {st.ExplorerRestartCount}\r\n" +
                $"Handles: Progman=0x{st.ProgmanHandle:X}, DefView=0x{st.DefViewHandle:X}, ListView=0x{st.ShellListViewHandle:X}\r\n" +
                $"Note: {st.DiagnosticMessage}";
        }

        if (_suspensionStatusLabel is not null)
        {
            var sup = _suspensionMonitor.CurrentState;
            _suspensionStatusLabel.Text = $"State: {(sup.IsSuspended ? "SUSPENDED" : "ACTIVE")} ({sup.Reason}) | Last Resume: {sup.LastResumeMs:0.0} ms";
        }

        if (_hotkeyStatusLabel is not null)
        {
            var hk = _hotkeyManager.LastResult;
            _hotkeyStatusLabel.Text = hk.Success ? $"Active: {hk.Shortcut}" : $"Conflict: {hk.ErrorMessage}";
            _hotkeyStatusLabel.ForeColor = hk.Success ? Color.FromArgb(0x16, 0x65, 0x34) : Color.FromArgb(0x99, 0x1B, 0x1B);
        }
    }

    private void BuildAllPages()
    {
        _pages["General"] = BuildGeneralPage();
        _pages["Desktop"] = BuildDesktopPage();
        _pages["Widgets"] = BuildWidgetsPage();
        _pages["Terminal"] = BuildTerminalPage();
        _pages["App Aliases"] = BuildAliasesPage();
        _pages["Performance"] = BuildPerformancePage();
        _pages["Windows Integration"] = BuildWindowsPage();
    }

    private Control BuildGeneralPage()
    {
        var grid = CreateFormGrid("General & Startup");
        var s = _controller.Settings;

        AddCheckRow(grid, "Launch KAROS automatically with Windows", _startupManager.IsEnabled() || s.Windows.LaunchAtStartup, val =>
        {
            bool applied = _startupManager.SetEnabled(val);
            if (!applied && val)
            {
                MessageBox.Show(
                    "Startup registration requires running the compiled KAROS.exe directly (not 'dotnet run').",
                    "KAROS Startup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            _controller.UpdateSettings(cfg => cfg.Windows.LaunchAtStartup = val && applied);
        });

        AddCheckRow(grid, "Open terminal on empty-desktop double-click", s.Windows.OpenTerminalOnEmptyDesktopDoubleClick, val =>
            _controller.UpdateSettings(cfg => cfg.Windows.OpenTerminalOnEmptyDesktopDoubleClick = val));

        var hkBox = new TextBox { Width = 150, Text = s.Terminal.Hotkey, Font = new Font("Consolas", 9.5f) };
        var hkApply = CreateWin7Button("Apply", 80);
        _hotkeyStatusLabel = new Label { AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        hkApply.Click += (_, _) =>
        {
            var res = _hotkeyManager.Register(hkBox.Text);
            if (res.Success)
            {
                _controller.UpdateSettings(cfg => cfg.Terminal.Hotkey = res.Shortcut);
                hkBox.Text = res.Shortcut;
            }
            RefreshDiagnosticLabels();
        };

        var hkGroup = WrapHorizontal(hkBox, hkApply);
        AddGridRow(grid, "Global Terminal Hotkey", hkGroup);
        AddFullSpanControl(grid, _hotkeyStatusLabel);

        return grid;
    }

    private Control BuildDesktopPage()
    {
        var grid = CreateFormGrid("Desktop Background & Layout");
        var a = _controller.Settings.Appearance;
        var w = _controller.Settings.Widgets;

        AddColorRow(grid, "Background Color", a.DesktopBackground, allowAuto: false, val =>
            _controller.UpdateSettings(cfg => { cfg.Appearance.DesktopBackground = val; cfg.Appearance.BackgroundMode = "solid"; }));

        AddColorRow(grid, "Desktop Foreground", a.DesktopForeground, allowAuto: true, val =>
            _controller.UpdateSettings(cfg => cfg.Appearance.DesktopForeground = val));

        var fitCombo = CreateCombo(["cover", "contain", "stretch", "center", "tile"], a.ImageFit, val =>
            _controller.UpdateSettings(cfg => cfg.Appearance.ImageFit = val));
        AddGridRow(grid, "Image Fit Mode", fitCombo);

        var importBtn = CreateWin7Button("Import Image...", 124);
        var useSolidBtn = CreateWin7Button("Use Solid Color", 124);
        importBtn.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog
            {
                Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp",
                Title = "Import Local Wallpaper Image"
            };
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                try { _controller.ImportWallpaperImage(dlg.FileName); }
                catch (Exception ex) { MessageBox.Show($"Failed to import image: {ex.Message}", "KAROS", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        };
        useSolidBtn.Click += (_, _) => _controller.UpdateSettings(cfg => cfg.Appearance.BackgroundMode = "solid");
        AddGridRow(grid, "Wallpaper Image", WrapHorizontal(importBtn, useSolidBtn));

        AddNumericRow(grid, "Widget Inset Left (px)", w.InsetLeft, 0, 400, v => _controller.UpdateSettings(cfg => cfg.Widgets.InsetLeft = v));
        AddNumericRow(grid, "Widget Inset Top (px)", w.InsetTop, 0, 400, v => _controller.UpdateSettings(cfg => cfg.Widgets.InsetTop = v));
        AddNumericRow(grid, "Widget Gap (px)", w.Gap, 0, 48, v => _controller.UpdateSettings(cfg => cfg.Widgets.Gap = v));

        return grid;
    }

    private Control BuildWidgetsPage()
    {
        var grid = CreateFormGrid("Clock, Calendar & To-do Widgets");
        var a = _controller.Settings.Appearance;
        var w = _controller.Settings.Widgets;

        var showMaster = AddCheckRow(grid, "Show desktop widgets on wallpaper", w.ShowWidgets, val =>
            _controller.UpdateSettings(cfg => cfg.Widgets.ShowWidgets = val));
        var showClock = AddCheckRow(grid, "Show Clock widget", w.ShowClock, val =>
            _controller.UpdateSettings(cfg => cfg.Widgets.ShowClock = val), indent: 18);
        var showCalendar = AddCheckRow(grid, "Show Calendar widget", w.ShowCalendar, val =>
            _controller.UpdateSettings(cfg => cfg.Widgets.ShowCalendar = val), indent: 18);
        var showTodo = AddCheckRow(grid, "Show To-do list widget", w.ShowTodo, val =>
            _controller.UpdateSettings(cfg => cfg.Widgets.ShowTodo = val), indent: 18);

        void SyncChildWidgetToggleState()
        {
            bool enabled = showMaster.Checked;
            showClock.Enabled = enabled;
            showCalendar.Enabled = enabled;
            showTodo.Enabled = enabled;
        }
        SyncChildWidgetToggleState();
        showMaster.CheckedChanged += (_, _) => SyncChildWidgetToggleState();

        AddColorRow(grid, "Panel Background", a.PanelBackground, allowAuto: false, val =>
            _controller.UpdateSettings(cfg => cfg.Appearance.PanelBackground = val));
        AddColorRow(grid, "Panel Text Color", a.PanelForeground, allowAuto: true, val =>
            _controller.UpdateSettings(cfg => cfg.Appearance.PanelForeground = val));
        AddColorRow(grid, "Widget Border Color", a.BorderColor, allowAuto: false, val =>
            _controller.UpdateSettings(cfg => cfg.Appearance.BorderColor = val));
        AddColorRow(grid, "Today Highlight Color", a.AccentColor, allowAuto: false, val =>
            _controller.UpdateSettings(cfg => cfg.Appearance.AccentColor = val));

        var clockMode = w.Use24HourClockOverride switch { true => "24-hour", false => "12-hour", _ => "Windows Regional" };
        AddGridRow(grid, "Clock Format", CreateCombo(["Windows Regional", "24-hour", "12-hour"], clockMode, sel =>
            _controller.UpdateSettings(cfg => cfg.Widgets.Use24HourClockOverride = sel switch
            {
                "24-hour" => true,
                "12-hour" => false,
                _ => null
            })));

        string[] dayOpts = ["Windows Locale", "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
        var curDow = w.FirstDayOfWeekOverride.HasValue ? dayOpts[w.FirstDayOfWeekOverride.Value + 1] : "Windows Locale";
        AddGridRow(grid, "Calendar Week Start", CreateCombo(dayOpts, curDow, sel =>
        {
            int idx = Array.IndexOf(dayOpts, sel);
            _controller.UpdateSettings(cfg => cfg.Widgets.FirstDayOfWeekOverride = idx <= 0 ? null : idx - 1);
        }));

        AddNumericRow(grid, "Top Cell Width (px)", w.TopCellWidth, 180, 420, v => _controller.UpdateSettings(cfg => cfg.Widgets.TopCellWidth = v));
        AddNumericRow(grid, "Clock/Calendar Height (px)", w.TopRowHeight, 150, 360, v => _controller.UpdateSettings(cfg => cfg.Widgets.TopRowHeight = v));
        AddNumericRow(grid, "To-do Height (px)", w.TodoHeight, 140, 520, v => _controller.UpdateSettings(cfg => cfg.Widgets.TodoHeight = v));

        return grid;
    }

    private Control BuildTerminalPage()
    {
        var grid = CreateFormGrid("Command Terminal & Prompt");
        var t = _controller.Settings.Terminal;

        var userBox = new TextBox { Width = 160, Text = t.PromptUser, Font = new Font("Consolas", 9.5f) };
        userBox.TextChanged += (_, _) =>
        {
            var val = userBox.Text.Trim();
            if (!string.IsNullOrEmpty(val))
            {
                _controller.UpdateSettings(cfg => cfg.Terminal.PromptUser = val);
                TerminalThemeRefreshRequested?.Invoke();
            }
        };
        AddGridRow(grid, "Prompt User Name", userBox);

        var hostBox = new TextBox { Width = 160, Text = t.PromptHost, Font = new Font("Consolas", 9.5f) };
        hostBox.TextChanged += (_, _) =>
        {
            var val = hostBox.Text.Trim();
            if (!string.IsNullOrEmpty(val))
            {
                _controller.UpdateSettings(cfg => cfg.Terminal.PromptHost = val);
                TerminalThemeRefreshRequested?.Invoke();
            }
        };
        AddGridRow(grid, "Prompt Host Name", hostBox);

        AddColorRow(grid, "Terminal Background", t.BackgroundColor, allowAuto: false, val =>
        {
            _controller.UpdateSettings(cfg => cfg.Terminal.BackgroundColor = val);
            TerminalThemeRefreshRequested?.Invoke();
        });
        AddColorRow(grid, "Terminal Foreground", t.ForegroundColor, allowAuto: true, val =>
        {
            _controller.UpdateSettings(cfg => cfg.Terminal.ForegroundColor = val);
            TerminalThemeRefreshRequested?.Invoke();
        });
        AddColorRow(grid, "Title Bar Color", t.TitleBarBackground, allowAuto: false, val =>
        {
            _controller.UpdateSettings(cfg => cfg.Terminal.TitleBarBackground = val);
            TerminalThemeRefreshRequested?.Invoke();
        });
        AddColorRow(grid, "Window Border Color", t.BorderColor, allowAuto: false, val =>
        {
            _controller.UpdateSettings(cfg => cfg.Terminal.BorderColor = val);
            TerminalThemeRefreshRequested?.Invoke();
        });

        AddNumericRow(grid, "Font Size (pt)", t.FontSize, 9, 24, v =>
        {
            _controller.UpdateSettings(cfg => cfg.Terminal.FontSize = v);
            TerminalThemeRefreshRequested?.Invoke();
        });

        AddCheckRow(grid, "Blur KAROS wallpaper behind open terminal", t.BlurWallpaperBehindTerminal, val =>
            _controller.UpdateSettings(cfg => cfg.Terminal.BlurWallpaperBehindTerminal = val));

        return grid;
    }

    private Control BuildAliasesPage()
    {
        var grid = CreateFormGrid("Terminal App Aliases (code, ps, brave, whatsapp...)");

        var aliasBox = new TextBox { Width = 110, PlaceholderText = "alias (e.g. ps)", Font = new Font("Consolas", 9.5f) };
        var targetBox = new TextBox { Width = 210, PlaceholderText = "app name or path", Font = new Font("Consolas", 9.5f) };
        var addBtn = CreateWin7Button("Add / Update", 104);

        var list = new ListBox
        {
            Height = 220,
            Font = new Font("Consolas", 9.5f),
            BorderStyle = BorderStyle.FixedSingle
        };

        void ReloadList()
        {
            list.Items.Clear();
            foreach (var kv in _controller.Settings.AppAliases.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                list.Items.Add($"{kv.Key,-12} -> {kv.Value}");
            }
        }
        ReloadList();

        addBtn.Click += (_, _) =>
        {
            var k = aliasBox.Text.Trim().ToLowerInvariant();
            var v = targetBox.Text.Trim();
            if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v)) return;
            _controller.UpdateSettings(cfg => cfg.AppAliases[k] = v);
            aliasBox.Clear();
            targetBox.Clear();
            ReloadList();
        };

        var delBtn = CreateWin7Button("Remove Selected", 130);
        delBtn.Click += (_, _) =>
        {
            if (list.SelectedItem is not string line) return;
            var key = line.Split("->", 2)[0].Trim();
            _controller.UpdateSettings(cfg => cfg.AppAliases.Remove(key));
            ReloadList();
        };

        var resetBtn = CreateWin7Button("Reset Aliases", 110);
        resetBtn.Click += (_, _) =>
        {
            _controller.UpdateSettings(cfg => cfg.AppAliases = KarosSettings.CreateDefaultAppAliases());
            ReloadList();
        };

        AddGridRow(grid, "Add Alias", WrapHorizontal(aliasBox, targetBox, addBtn));
        AddFullSpanControl(grid, list);
        AddFullSpanControl(grid, WrapHorizontal(delBtn, resetBtn));
        return grid;
    }

    private Control BuildPerformancePage()
    {
        var grid = CreateFormGrid("Performance & Power Suspension");
        var p = _controller.Settings.Performance;

        AddCheckRow(grid, "Pause rendering when fullscreen app covers monitor", p.PauseOnFullscreen, v => _controller.UpdateSettings(cfg => cfg.Performance.PauseOnFullscreen = v));
        AddCheckRow(grid, "Pause rendering when maximized window covers desktop", p.PauseOnMaximizedWindow, v => _controller.UpdateSettings(cfg => cfg.Performance.PauseOnMaximizedWindow = v));
        AddCheckRow(grid, "Pause rendering when Windows session is locked", p.PauseOnSessionLock, v => _controller.UpdateSettings(cfg => cfg.Performance.PauseOnSessionLock = v));
        AddCheckRow(grid, "Pause rendering when display powers off", p.PauseOnDisplayOff, v => _controller.UpdateSettings(cfg => cfg.Performance.PauseOnDisplayOff = v));
        AddCheckRow(grid, "Pause rendering during system sleep / hibernation", p.PauseOnSleep, v => _controller.UpdateSettings(cfg => cfg.Performance.PauseOnSleep = v));

        _suspensionStatusLabel = new Label
        {
            AutoSize = true,
            Font = new Font("Consolas", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0x1E, 0x3A, 0x5F),
            Margin = new Padding(0, 12, 0, 4)
        };
        AddFullSpanControl(grid, _suspensionStatusLabel);
        return grid;
    }

    private Control BuildWindowsPage()
    {
        var grid = CreateFormGrid("Windows Shell Integration & Diagnostics");
        var w = _controller.Settings.Windows;

        AddCheckRow(grid, "Auto-hide Windows Taskbar while KAROS runs (SHAppBarMessage)", w.AutoHideTaskbar, val =>
        {
            _controller.UpdateSettings(cfg => cfg.Windows.AutoHideTaskbar = val);
            _taskbarController.ApplyPreference(val);
        });

        var reattachBtn = CreateWin7Button("Reattach Wallpaper", 150);
        reattachBtn.Click += (_, _) => _wallpaperForm.VerifyDesktopAttachmentHealth();

        var restoreTaskbarBtn = CreateWin7Button("Restore Taskbar", 140);
        restoreTaskbarBtn.Click += (_, _) =>
        {
            _controller.UpdateSettings(cfg => cfg.Windows.AutoHideTaskbar = false);
            _taskbarController.RestoreOriginalState();
        };

        var openLogsBtn = CreateWin7Button("Open Logs", 110);
        openLogsBtn.Click += (_, _) =>
        {
            _paths.EnsureDirectoriesExist();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.LogsDirectory}\"") { UseShellExecute = true });
        };

        AddGridRow(grid, "Recovery Tools", WrapHorizontal(reattachBtn, restoreTaskbarBtn, openLogsBtn));

        _desktopStatusLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            Padding = new Padding(10),
            Margin = new Padding(0, 12, 0, 4),
            Font = new Font("Consolas", 8.5f)
        };
        AddFullSpanControl(grid, _desktopStatusLabel);
        return grid;
    }

    private static TableLayoutPanel CreateFormGrid(string sectionTitle)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(0, 0, 8, 8)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));

        var heading = new Label
        {
            Text = sectionTitle,
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0x11, 0x18, 0x27),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        AddFullSpanControl(grid, heading);
        return grid;
    }

    private static void AddGridRow(TableLayoutPanel grid, string labelText, Control editor)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var label = new Label
        {
            Text = labelText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 12, 6),
            ForeColor = Color.FromArgb(0x1F, 0x29, 0x37)
        };

        editor.Anchor = AnchorStyles.Left;
        editor.Margin = new Padding(0, 4, 0, 4);

        grid.Controls.Add(label, 0, row);
        grid.Controls.Add(editor, 1, row);
    }

    private static void AddFullSpanControl(TableLayoutPanel grid, Control ctrl)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        ctrl.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        grid.Controls.Add(ctrl, 0, row);
        grid.SetColumnSpan(ctrl, 2);
    }

    private static CheckBox AddCheckRow(TableLayoutPanel grid, string label, bool initial, Action<bool> onChanged, int indent = 0)
    {
        var cb = new CheckBox
        {
            Text = label,
            Checked = initial,
            AutoSize = true,
            Margin = new Padding(indent, 4, 0, 6)
        };
        cb.CheckedChanged += (_, _) => onChanged(cb.Checked);
        AddFullSpanControl(grid, cb);
        return cb;
    }

    private static void AddNumericRow(TableLayoutPanel grid, string label, int initial, int min, int max, Action<int> onChanged)
    {
        var num = new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp(initial, min, max),
            Width = 100
        };
        num.ValueChanged += (_, _) => onChanged((int)num.Value);
        AddGridRow(grid, label, num);
    }

    private static void AddColorRow(TableLayoutPanel grid, string label, string initial, bool allowAuto, Action<string> onChanged)
    {
        var swatch = new Panel
        {
            Size = new Size(22, 22),
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 1, 6, 0)
        };
        UpdateSwatch(swatch, initial);

        var box = new TextBox
        {
            Width = 96,
            Text = initial,
            Font = new Font("Consolas", 9.5f),
            Margin = new Padding(0, 0, 6, 0)
        };

        var pickBtn = CreateWin7Button("Pick...", 64);
        pickBtn.Click += (_, _) =>
        {
            using var dlg = new ColorDialog();
            if (ColorService.TryNormalizeHexColor(box.Text, out _))
            {
                var (r, g, b) = ColorService.ParseRgb(box.Text);
                dlg.Color = Color.FromArgb(r, g, b);
            }
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                var hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                box.Text = hex;
                UpdateSwatch(swatch, hex);
                onChanged(hex);
            }
        };

        var items = new List<Control> { swatch, box, pickBtn };
        if (allowAuto)
        {
            var autoBtn = CreateWin7Button("Auto", 56);
            autoBtn.Click += (_, _) =>
            {
                box.Text = "auto";
                UpdateSwatch(swatch, "auto");
                onChanged("auto");
            };
            items.Add(autoBtn);
        }

        box.Leave += (_, _) =>
        {
            var t = box.Text.Trim();
            if (allowAuto && t.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                UpdateSwatch(swatch, "auto");
                onChanged("auto");
            }
            else if (ColorService.TryNormalizeHexColor(t, out var norm))
            {
                box.Text = norm;
                UpdateSwatch(swatch, norm);
                onChanged(norm);
            }
        };

        AddGridRow(grid, label, WrapHorizontal(items.ToArray()));
    }

    private static void UpdateSwatch(Panel swatch, string colorValue)
    {
        if (ColorService.TryNormalizeHexColor(colorValue, out _))
        {
            var (r, g, b) = ColorService.ParseRgb(colorValue);
            swatch.BackColor = Color.FromArgb(r, g, b);
        }
        else
        {
            swatch.BackColor = SystemColors.ControlDark;
        }
    }

    private static ComboBox CreateCombo(string[] items, string selected, Action<string> onChanged)
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 180
        };
        combo.Items.AddRange(items);
        combo.SelectedItem = selected;
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (combo.SelectedItem is string val) onChanged(val);
        };
        return combo;
    }

    private static FlowLayoutPanel WrapHorizontal(params Control[] controls)
    {
        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        foreach (var c in controls) flow.Controls.Add(c);
        return flow;
    }

    private static Button CreateWin7Button(string text, int width) => new()
    {
        Text = text,
        Width = width,
        Height = 25,
        FlatStyle = FlatStyle.System
    };

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _wallpaperForm.AttachmentStatusChanged -= OnStatusUpdate;
        _suspensionMonitor.StateChanged -= OnSuspensionUpdate;
        base.OnFormClosing(e);
    }
}
