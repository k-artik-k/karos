using System.Drawing.Drawing2D;
using System.Drawing.Text;
using KAROS.Core.Commands;
using KAROS.Core.Services;
using KAROS.Host.Desktop;
using KAROS.Host.Services;
using KAROS.Host.Win32;

namespace KAROS.Host.Windows;

/// <summary>
/// Windows 7 Aero-themed command terminal with glossy glass title bar, glowing icons,
/// joined Aero caption cluster, kartik@karos:$ prompt, Tab autocomplete, and persistent history.
/// </summary>
public sealed class TerminalForm : Form
{
    private const int TitleBarHeight = 32;
    private const int FramePadding = 5;
    private const int TopFramePadding = 2;
    private const int ResizeGripSize = 6;

    private readonly KarosRuntimeController _controller;
    private readonly CommandRegistry _registry;
    private readonly ICommandEnvironment _commandEnv;
    private readonly MonitorManager _monitorManager;

    private readonly Win7TitleBar _titleBar;
    private readonly AeroToolIconButton _clearBtn;
    private readonly AeroToolIconButton _settingsBtn;
    private readonly AeroCaptionCluster _captionCluster;
    private readonly ContextMenuStrip _systemMenu;
    private readonly Panel _bodyContainer;
    private readonly RichTextBox _outputBox;
    private readonly Panel _promptBar;
    private readonly Label _promptLabel;
    private readonly TextBox _inputBox;
    private readonly Label _suggestionLabel;
    private readonly ToolTip _toolTip = new();

    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private string _historyDraft = string.Empty;
    private IReadOnlyList<string> _tabCandidates = [];
    private int _tabCandidateIndex;
    private bool _isCustomMaximized;
    private Rectangle _restoreBounds;
    private bool _suppressBoundsSave;
    private Font? _monoFont;
    private Font? _promptBoldFont;
    private Font? _hintFont;
    private string _loadedFontKey = string.Empty;

    public event Action<bool>? BlurActiveChanged;
    public event Action? SettingsRequested;
    public event Action? QuitApplicationRequested;

    public TerminalForm(
        KarosRuntimeController controller,
        CommandRegistry registry,
        ICommandEnvironment commandEnv,
        MonitorManager monitorManager)
    {
        _controller = controller;
        _registry = registry;
        _commandEnv = commandEnv;
        _monitorManager = monitorManager;

        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(480, 300);
        Text = "KAROS Command Prompt";
        DoubleBuffered = true;
        Padding = new Padding(FramePadding, TopFramePadding, FramePadding, FramePadding);

        _systemMenu = BuildSystemMenu();

        _titleBar = new Win7TitleBar
        {
            Dock = DockStyle.Top,
            Height = TitleBarHeight,
            Padding = new Padding(0, 0, 0, 0)
        };

        _captionCluster = new AeroCaptionCluster();
        _captionCluster.MinimizeClicked += (_, _) => MinimizeToBackground();
        _captionCluster.MaximizeClicked += (_, _) => ToggleMaximize();
        _captionCluster.CloseClicked += (_, _) => Close();
        _captionCluster.HoveredKindChanged += (_, kind) =>
        {
            var tip = kind switch
            {
                CaptionButtonKind.Minimize => "Minimize",
                CaptionButtonKind.Maximize => "Maximize",
                CaptionButtonKind.Restore => "Restore Down",
                CaptionButtonKind.Close => "Close (Esc)",
                _ => null
            };
            if (_toolTip.GetToolTip(_captionCluster) != tip)
            {
                _toolTip.SetToolTip(_captionCluster, tip);
            }
        };

        _settingsBtn = new AeroToolIconButton(AeroToolIconKind.Settings);
        _toolTip.SetToolTip(_settingsBtn, "KAROS Settings (settings)");
        _settingsBtn.Click += (_, _) => SettingsRequested?.Invoke();

        _clearBtn = new AeroToolIconButton(AeroToolIconKind.Clear);
        _toolTip.SetToolTip(_clearBtn, "Clear terminal (Ctrl+L)");

        void LayoutTitleControls()
        {
            int right = _titleBar.ClientSize.Width;
            _captionCluster.Location = new Point(right - _captionCluster.Width, 0);
            _settingsBtn.Location = new Point(_captionCluster.Left - _settingsBtn.Width - 6, 0);
            _clearBtn.Location = new Point(_settingsBtn.Left - _clearBtn.Width - 3, 0);
            _titleBar.RightReservedWidth = _titleBar.ClientSize.Width - _clearBtn.Left + 10;
        }

        _titleBar.Controls.Add(_clearBtn);
        _titleBar.Controls.Add(_settingsBtn);
        _titleBar.Controls.Add(_captionCluster);
        _titleBar.Resize += (_, _) => LayoutTitleControls();
        LayoutTitleControls();

        _titleBar.MouseDown += TitleBar_MouseDown;
        _titleBar.AppIconClicked += screenPoint => _systemMenu.Show(screenPoint);
        Activated += (_, _) => { _titleBar.IsWindowActive = true; _captionCluster.IsWindowActive = true; };
        Deactivate += (_, _) => { _titleBar.IsWindowActive = false; _captionCluster.IsWindowActive = false; };

        _bodyContainer = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 8, 10, 8)
        };

        _outputBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            ReadOnly = true,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.None,
            WordWrap = true,
            TabStop = false
        };
        _outputBox.MouseWheel += (_, e) =>
        {
            int lines = e.Delta > 0 ? -3 : 3;
            NativeMethods.SendMessage(_outputBox.Handle, 0x00B6 /* EM_LINESCROLL */, IntPtr.Zero, new IntPtr(lines));
        };

        _suggestionLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 20,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(0x88, 0xA0, 0xBC),
            Text = string.Empty
        };

        _promptBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            Padding = new Padding(0, 2, 0, 0)
        };

        _promptLabel = new Label
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(0, 2, 4, 0)
        };

        _inputBox = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None
        };

        _inputBox.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Tab)
            {
                e.IsInputKey = true;
            }
        };
        _inputBox.KeyDown += InputBox_KeyDown;
        _inputBox.TextChanged += InputBox_TextChanged;
        _outputBox.MouseUp += (_, _) =>
        {
            if (_outputBox.SelectionLength == 0)
            {
                _inputBox.Focus();
            }
        };
        _clearBtn.Click += (_, _) =>
        {
            _outputBox.Clear();
            _inputBox.Focus();
        };

        _promptBar.Controls.Add(_inputBox);
        _promptBar.Controls.Add(_promptLabel);

        _bodyContainer.Controls.Add(_outputBox);
        _bodyContainer.Controls.Add(_suggestionLabel);
        _bodyContainer.Controls.Add(_promptBar);

        Controls.Add(_bodyContainer);
        Controls.Add(_titleBar);

        _history.AddRange(_controller.Settings.Terminal.CommandHistory);
        _historyIndex = _history.Count;

        ApplyTheme();
        RestoreWindowBounds();
        PrintBanner();
        UpdatePrompt();
    }

    public void OpenAndFocus()
    {
        ApplyTheme();
        UpdatePrompt();
        RestoreWindowBounds();
        if (!Visible)
        {
            Show();
        }
        WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
        _inputBox.Focus();
        UpdateBlurState();
    }

    public void ToggleTerminal()
    {
        if (Visible)
        {
            HideTerminal();
        }
        else
        {
            OpenAndFocus();
        }
    }

    public void HideTerminal()
    {
        SaveCurrentBounds();
        BlurActiveChanged?.Invoke(false);
        Hide();
    }

    public void MinimizeToBackground()
    {
        SaveCurrentBounds();
        BlurActiveChanged?.Invoke(false);
        Hide();
    }

    public void ApplyTheme()
    {
        var t = _controller.Settings.Terminal;
        var bg = ParseColorOrDefault(t.BackgroundColor, Color.Black);
        var fg = ParseColorOrDefault(ColorService.ResolveForeground(t.BackgroundColor, t.ForegroundColor), Color.White);
        var titleBg = ParseColorOrDefault(t.TitleBarBackground, Color.FromArgb(0xD0, 0xDF, 0xEE));
        var titleFg = ParseColorOrDefault(t.TitleBarForeground, Color.FromArgb(0x11, 0x18, 0x27));
        var frameBg = ParseColorOrDefault(t.BorderColor, Color.FromArgb(0x4D, 0x6C, 0x8F));

        var fontFamily = string.IsNullOrWhiteSpace(t.FontFamily) ? "Consolas" : t.FontFamily;
        int fontSize = Math.Clamp(t.FontSize, 9, 28);
        var fontKey = $"{fontFamily}|{fontSize}";

        if (!string.Equals(fontKey, _loadedFontKey, StringComparison.Ordinal))
        {
            _loadedFontKey = fontKey;
            var oldMono = _monoFont;
            var oldBold = _promptBoldFont;
            var oldHint = _hintFont;

            _monoFont = new Font(fontFamily, fontSize);
            _promptBoldFont = new Font(_monoFont, FontStyle.Bold);
            _hintFont = new Font(_monoFont.FontFamily, Math.Max(8.5f, _monoFont.Size - 2f));

            _outputBox.Font = _monoFont;
            _promptLabel.Font = _promptBoldFont;
            _inputBox.Font = _monoFont;
            _suggestionLabel.Font = _hintFont;

            oldMono?.Dispose();
            oldBold?.Dispose();
            oldHint?.Dispose();
        }

        BackColor = frameBg;
        _titleBar.SetThemeColors(titleBg, titleFg, frameBg);
        _clearBtn.SetThemeColors(titleBg, frameBg);
        _settingsBtn.SetThemeColors(titleBg, frameBg);
        _captionCluster.SetThemeColors(titleBg, frameBg);

        _bodyContainer.BackColor = bg;
        _outputBox.BackColor = bg;
        _outputBox.ForeColor = fg;

        _promptBar.BackColor = bg;
        _promptLabel.BackColor = bg;
        _promptLabel.ForeColor = Color.FromArgb(0x7C, 0xF2, 0x9C);

        _inputBox.BackColor = bg;
        _inputBox.ForeColor = fg;

        _suggestionLabel.BackColor = bg;

        UpdatePrompt();
        Invalidate();
    }

    public void UpdatePrompt()
    {
        var user = string.IsNullOrWhiteSpace(_controller.Settings.Terminal.PromptUser) ? "kartik" : _controller.Settings.Terminal.PromptUser.Trim();
        var host = string.IsNullOrWhiteSpace(_controller.Settings.Terminal.PromptHost) ? "karos" : _controller.Settings.Terminal.PromptHost.Trim();
        _promptLabel.Text = $"{user}@{host}:$ ";
        _titleBar.TitleText = $"{user}@{host} — KAROS";
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        NativeMethods.DisableRoundedCorners(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // Windows 7 Aero glossy glass frame with crisp outer border & inner specular bevel
        var g = e.Graphics;
        var r = ClientRectangle;
        var t = _controller.Settings.Terminal;
        var titleBase = ParseColorOrDefault(t.TitleBarBackground, Color.FromArgb(0xD0, 0xDF, 0xEE));
        var borderBase = ParseColorOrDefault(t.BorderColor, Color.FromArgb(0x4D, 0x6C, 0x8F));

        var outerRim = BlendColor(borderBase, Color.Black, 0.56f);
        var frameTop = BlendColor(titleBase, Color.White, 0.45f);
        var frameBot = BlendColor(borderBase, titleBase, 0.42f);

        using (var frameBrush = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, r.Width), Math.Max(1, r.Height)), frameTop, frameBot, LinearGradientMode.Vertical))
        {
            g.FillRectangle(frameBrush, r);
        }

        using var outerDark = new Pen(outerRim);
        using var innerHighlight = new Pen(Color.FromArgb(220, Color.White));
        using var innerGlowTint = new Pen(Color.FromArgb(90, 140, 215, 255));
        using var bodyHairline = new Pen(BlendColor(borderBase, Color.Black, 0.28f));

        g.DrawRectangle(outerDark, 0, 0, r.Width - 1, r.Height - 1);
        g.DrawRectangle(innerHighlight, 1, 1, r.Width - 3, r.Height - 3);
        g.DrawRectangle(innerGlowTint, 2, 2, r.Width - 5, r.Height - 5);

        int bodyLeft = _bodyContainer.Left - 1;
        int bodyTop = _titleBar.Bottom - 1;
        int bodyWidth = _bodyContainer.Width + 1;
        int bodyHeight = _bodyContainer.Height + 1;
        g.DrawRectangle(bodyHairline, bodyLeft, bodyTop, bodyWidth, bodyHeight);
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        if (!_suppressBoundsSave && Visible && !_isCustomMaximized)
        {
            SaveCurrentBounds();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
        if (!_suppressBoundsSave && Visible && !_isCustomMaximized)
        {
            SaveCurrentBounds();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateBlurState();
    }

    private void UpdateBlurState()
    {
        bool shouldBlur = Visible && _controller.Settings.Terminal.BlurWallpaperBehindTerminal;
        BlurActiveChanged?.Invoke(shouldBlur);
    }

    private void RestoreWindowBounds()
    {
        _suppressBoundsSave = true;
        try
        {
            var t = _controller.Settings.Terminal;
            var screen = Screen.PrimaryScreen ?? Screen.AllScreens[0];
            var area = screen.WorkingArea;

            int w = Math.Clamp(t.Width > 0 ? t.Width : 780, 480, area.Width);
            int h = Math.Clamp(t.Height > 0 ? t.Height : 480, 300, area.Height);
            int x = t.Left ?? area.Left + (area.Width - w) / 2;
            int y = t.Top ?? area.Top + (area.Height - h) / 2;

            Bounds = MonitorManager.ClampWindowToScreen(new Rectangle(x, y, w, h), screen);
        }
        finally
        {
            _suppressBoundsSave = false;
        }
    }

    private void SaveCurrentBounds()
    {
        if (_isCustomMaximized || WindowState != FormWindowState.Normal) return;
        _controller.UpdateSettings(s =>
        {
            s.Terminal.Left = Left;
            s.Terminal.Top = Top;
            s.Terminal.Width = Width;
            s.Terminal.Height = Height;
        });
    }

    private void ToggleMaximize()
    {
        var screen = Screen.FromControl(this);
        if (_isCustomMaximized)
        {
            _isCustomMaximized = false;
            Bounds = MonitorManager.ClampWindowToScreen(_restoreBounds, screen);
            _captionCluster.IsMaximized = false;
        }
        else
        {
            _restoreBounds = Bounds;
            _isCustomMaximized = true;
            Bounds = screen.WorkingArea;
            _captionCluster.IsMaximized = true;
        }
        Invalidate();
    }

    private void TitleBar_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;

        if (e.Clicks >= 2)
        {
            ToggleMaximize();
            return;
        }

        if (!_isCustomMaximized)
        {
            NativeMethods.ReleaseCapture();
            NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, new IntPtr(NativeMethods.HTCAPTION), IntPtr.Zero);
        }
    }

    private ContextMenuStrip BuildSystemMenu()
    {
        var menu = new ContextMenuStrip();
        var restoreItem = new ToolStripMenuItem("Restore", null, (_, _) => { if (_isCustomMaximized) ToggleMaximize(); });
        var minItem = new ToolStripMenuItem("Minimize", null, (_, _) => MinimizeToBackground());
        var maxItem = new ToolStripMenuItem("Maximize", null, (_, _) => { if (!_isCustomMaximized) ToggleMaximize(); });
        menu.Items.Add(restoreItem);
        menu.Items.Add(minItem);
        menu.Items.Add(maxItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Clear Terminal", null, (_, _) => { _outputBox.Clear(); _inputBox.Focus(); });
        menu.Items.Add("KAROS Settings...", null, (_, _) => SettingsRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Hide Terminal (Esc)", null, (_, _) => Close());
        menu.Opening += (_, _) =>
        {
            restoreItem.Enabled = _isCustomMaximized;
            maxItem.Enabled = !_isCustomMaximized;
        };
        return menu;
    }

    private void InputBox_TextChanged(object? sender, EventArgs e)
    {
        _tabCandidates = [];
        _tabCandidateIndex = 0;

        var text = _inputBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _suggestionLabel.Text = string.Empty;
            return;
        }

        var suggestions = _registry.GetSuggestions(text, _commandEnv);
        _suggestionLabel.Text = suggestions.Count > 0
            ? "Suggest: " + string.Join("  |  ", suggestions.Take(5))
            : string.Empty;
    }

    private void InputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            ExecuteCurrentInput();
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            Close();
            return;
        }

        if (e.Control && e.KeyCode == Keys.A)
        {
            e.SuppressKeyPress = true;
            _inputBox.SelectAll();
            return;
        }

        if (e.Control && e.KeyCode == Keys.Back)
        {
            e.SuppressKeyPress = true;
            int pos = _inputBox.SelectionStart;
            if (pos > 0)
            {
                var txt = _inputBox.Text;
                int i = pos - 1;
                while (i > 0 && char.IsWhiteSpace(txt[i])) i--;
                while (i > 0 && !char.IsWhiteSpace(txt[i - 1])) i--;
                _inputBox.Text = txt.Remove(i, pos - i);
                _inputBox.SelectionStart = i;
            }
            return;
        }

        if (e.Control && e.KeyCode == Keys.L)
        {
            e.SuppressKeyPress = true;
            _outputBox.Clear();
            return;
        }

        if (e.KeyCode == Keys.Tab)
        {
            e.SuppressKeyPress = true;
            ApplyTabAutocomplete();
            return;
        }

        if (e.KeyCode == Keys.Up)
        {
            e.SuppressKeyPress = true;
            NavigateHistory(-1);
            return;
        }

        if (e.KeyCode == Keys.Down)
        {
            e.SuppressKeyPress = true;
            NavigateHistory(1);
        }
    }

    private void ExecuteCurrentInput()
    {
        var raw = _inputBox.Text.Trim();
        _inputBox.Clear();
        _suggestionLabel.Text = string.Empty;
        _tabCandidates = [];

        AppendLine($"{_promptLabel.Text}{raw}", CommandOutputSeverity.Info);

        if (string.IsNullOrEmpty(raw))
        {
            return;
        }

        if (_history.Count == 0 || !string.Equals(_history[^1], raw, StringComparison.Ordinal))
        {
            _history.Add(raw);
            if (_history.Count > 250) _history.RemoveAt(0);
            _controller.UpdateSettings(s => s.Terminal.CommandHistory = [.. _history]);
        }
        _historyIndex = _history.Count;

        var result = _registry.Execute(raw, _commandEnv);

        if (result.ClearTerminal)
        {
            _outputBox.Clear();
        }

        foreach (var line in result.Lines)
        {
            AppendLine(line.Text, line.Severity);
        }

        ApplyTheme();

        if (result.OpenSettings)
        {
            SettingsRequested?.Invoke();
        }

        if (result.QuitApplication)
        {
            QuitApplicationRequested?.Invoke();
            return;
        }

        if (result.CloseTerminal)
        {
            Close();
        }
    }

    private void ApplyTabAutocomplete()
    {
        if (_tabCandidates.Count == 0)
        {
            _tabCandidates = _registry.GetSuggestions(_inputBox.Text, _commandEnv);
            _tabCandidateIndex = 0;
        }
        else
        {
            _tabCandidateIndex = (_tabCandidateIndex + 1) % _tabCandidates.Count;
        }

        if (_tabCandidates.Count == 0) return;

        var chosen = _tabCandidates[_tabCandidateIndex];
        _inputBox.Text = chosen;
        _inputBox.SelectionStart = chosen.Length;
        _inputBox.SelectionLength = 0;
    }

    private void NavigateHistory(int delta)
    {
        if (_history.Count == 0) return;

        if (_historyIndex == _history.Count && delta < 0)
        {
            _historyDraft = _inputBox.Text;
        }

        int next = Math.Clamp(_historyIndex + delta, 0, _history.Count);
        _historyIndex = next;

        _inputBox.Text = next == _history.Count ? _historyDraft : _history[next];
        _inputBox.SelectionStart = _inputBox.Text.Length;
    }

    private void PrintBanner()
    {
        // Minimal clean terminal start
    }

    private void AppendLine(string text, CommandOutputSeverity severity)
    {
        var defaultFg = ParseColorOrDefault(
            ColorService.ResolveForeground(_controller.Settings.Terminal.BackgroundColor, _controller.Settings.Terminal.ForegroundColor),
            Color.White);

        Color color = severity switch
        {
            CommandOutputSeverity.Error => Color.FromArgb(0xFF, 0x6B, 0x6B),
            CommandOutputSeverity.Warning => Color.FromArgb(0xFF, 0xD1, 0x66),
            CommandOutputSeverity.Success => Color.FromArgb(0x7C, 0xF2, 0x9C),
            CommandOutputSeverity.Info => Color.FromArgb(0x88, 0xCC, 0xFF),
            _ => defaultFg
        };

        _outputBox.SelectionStart = _outputBox.TextLength;
        _outputBox.SelectionLength = 0;
        _outputBox.SelectionColor = color;
        _outputBox.AppendText(text + Environment.NewLine);
        _outputBox.SelectionColor = defaultFg;
        _outputBox.ScrollToCaret();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_NCHITTEST && !_isCustomMaximized)
        {
            var pt = PointToClient(Cursor.Position);
            int hit = GetResizeHitTest(pt);
            if (hit != 0)
            {
                m.Result = new IntPtr(hit);
                return;
            }
        }
        base.WndProc(ref m);
    }

    private int GetResizeHitTest(Point pt)
    {
        bool left = pt.X <= ResizeGripSize;
        bool right = pt.X >= Width - ResizeGripSize;
        bool top = pt.Y <= ResizeGripSize;
        bool bottom = pt.Y >= Height - ResizeGripSize;

        if (top && left) return 13;
        if (top && right) return 14;
        if (bottom && left) return 16;
        if (bottom && right) return 17;
        if (left) return 10;
        if (right) return 11;
        if (top) return 12;
        if (bottom) return 15;
        return 0;
    }

    private static Color ParseColorOrDefault(string hex, Color fallback)
    {
        if (!ColorService.TryNormalizeHexColor(hex, out _)) return fallback;
        var (r, g, b) = ColorService.ParseRgb(hex);
        return Color.FromArgb(r, g, b);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveCurrentBounds();
        BlurActiveChanged?.Invoke(false);
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
            _systemMenu.Dispose();
            _monoFont?.Dispose();
            _promptBoldFont?.Dispose();
            _hintFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Color BlendColor(Color a, Color b, float amount)
    {
        float t = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(a.A + (b.A - a.A) * t),
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static void PaintAeroGlassSurface(
        Graphics g,
        Rectangle rect,
        Color titleBase,
        Color borderBase,
        bool isActive,
        bool drawDiagonalStreaks)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;

        int splitY = Math.Max(1, (int)(rect.Height * 0.46f));
        var upperTop = BlendColor(titleBase, Color.White, isActive ? 0.68f : 0.78f);
        var upperBot = BlendColor(titleBase, Color.White, isActive ? 0.25f : 0.45f);
        var lowerTop = BlendColor(titleBase, borderBase, isActive ? 0.28f : 0.14f);
        var lowerBot = BlendColor(titleBase, Color.White, isActive ? 0.18f : 0.32f);

        using (var topBrush = new LinearGradientBrush(new Rectangle(rect.X, rect.Y, rect.Width, splitY), upperTop, upperBot, LinearGradientMode.Vertical))
        {
            g.FillRectangle(topBrush, rect.X, rect.Y, rect.Width, splitY);
        }

        int lowerH = Math.Max(1, rect.Height - splitY);
        using (var botBrush = new LinearGradientBrush(new Rectangle(rect.X, rect.Y + splitY, rect.Width, lowerH), lowerTop, lowerBot, LinearGradientMode.Vertical))
        {
            g.FillRectangle(botBrush, rect.X, rect.Y + splitY, rect.Width, lowerH);
        }

        if (drawDiagonalStreaks)
        {
            var prevMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var streak1 = new SolidBrush(Color.FromArgb(isActive ? 42 : 24, Color.White));
            using var streak2 = new SolidBrush(Color.FromArgb(isActive ? 22 : 12, Color.White));

            g.FillPolygon(streak1,
            [
                new Point(rect.X + 46, rect.Y),
                new Point(rect.X + 94, rect.Y),
                new Point(rect.X + 66, rect.Bottom),
                new Point(rect.X + 18, rect.Bottom)
            ]);
            g.FillPolygon(streak2,
            [
                new Point(rect.X + 110, rect.Y),
                new Point(rect.X + 132, rect.Y),
                new Point(rect.X + 104, rect.Bottom),
                new Point(rect.X + 82, rect.Bottom)
            ]);
            g.SmoothingMode = prevMode;
        }

        using var horizonPen = new Pen(Color.FromArgb(isActive ? 140 : 95, Color.White));
        g.DrawLine(horizonPen, rect.X, rect.Y + splitY, rect.Right - 1, rect.Y + splitY);

        using var bottomGlossPen = new Pen(Color.FromArgb(75, Color.White));
        g.DrawLine(bottomGlossPen, rect.X, rect.Bottom - 2, rect.Right - 1, rect.Bottom - 2);
    }

    private static GraphicsPath CreateBottomRoundedRectPath(Rectangle rect, int radius, bool roundBottomLeft, bool roundBottomRight)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddLine(rect.Left, rect.Top, rect.Right, rect.Top);

        if (roundBottomRight && radius > 0)
        {
            path.AddLine(rect.Right, rect.Top, rect.Right, rect.Bottom - radius);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        }
        else
        {
            path.AddLine(rect.Right, rect.Top, rect.Right, rect.Bottom);
        }

        if (roundBottomLeft && radius > 0)
        {
            path.AddLine(rect.Right - radius, rect.Bottom, rect.Left + radius, rect.Bottom);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        }
        else
        {
            path.AddLine(rect.Right, rect.Bottom, rect.Left, rect.Bottom);
        }

        path.CloseFigure();
        return path;
    }

    private static void DrawRadialButtonGlow(Graphics g, Rectangle rect, Color centerColor, int alpha)
    {
        using var path = new GraphicsPath();
        var glowBounds = new Rectangle(rect.X - 6, rect.Y + 2, rect.Width + 12, rect.Height + 12);
        path.AddEllipse(glowBounds);
        using var pgb = new PathGradientBrush(path)
        {
            CenterPoint = new PointF(rect.X + rect.Width / 2f, rect.Bottom - 3f),
            CenterColor = Color.FromArgb(alpha, centerColor),
            SurroundColors = [Color.FromArgb(0, centerColor)]
        };
        g.FillRectangle(pgb, rect);
    }

    private static void DrawAeroGlyphHalo(Graphics g, PointF center, Color glowColor, int radius, int alpha)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(center.X - radius, center.Y - radius, radius * 2, radius * 2);
        using var pgb = new PathGradientBrush(path)
        {
            CenterPoint = center,
            CenterColor = Color.FromArgb(alpha, glowColor),
            SurroundColors = [Color.FromArgb(0, glowColor)]
        };
        g.FillPath(pgb, path);
    }

    private enum CaptionButtonKind { None, Minimize, Maximize, Restore, Close }
    private enum AeroToolIconKind { Clear, Settings }

    private sealed class Win7TitleBar : Panel
    {
        private Color _titleBase = Color.FromArgb(0xD0, 0xDF, 0xEE);
        private Color _titleFg = Color.FromArgb(0x11, 0x18, 0x27);
        private Color _borderBase = Color.FromArgb(0x4D, 0x6C, 0x8F);
        private string _titleText = "kartik@karos — KAROS";
        private bool _isWindowActive = true;
        private bool _iconHovered;

        public event Action<Point>? AppIconClicked;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int RightReservedWidth { get; set; } = 172;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string TitleText
        {
            get => _titleText;
            set { if (_titleText != value) { _titleText = value; Invalidate(); } }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsWindowActive
        {
            get => _isWindowActive;
            set { if (_isWindowActive != value) { _isWindowActive = value; Invalidate(); } }
        }

        public Win7TitleBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetThemeColors(Color titleBase, Color titleFg, Color borderBase)
        {
            _titleBase = titleBase;
            _titleFg = titleFg;
            _borderBase = borderBase;
            Invalidate();
        }

        private Rectangle GetIconHitRect()
        {
            int iconH = Math.Max(16, (int)Math.Round(Height * 0.62));
            int iconW = Math.Max(18, (int)Math.Round(iconH * 1.1));
            int y = Math.Max(2, (Height - iconH) / 2);
            return new Rectangle(5, y, iconW + 4, iconH);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_NCHITTEST)
            {
                var pt = PointToClient(Cursor.Position);
                if (pt.Y <= 4)
                {
                    m.Result = new IntPtr(NativeMethods.HTTRANSPARENT);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var iconRect = GetIconHitRect();
            bool overIcon = iconRect.Contains(e.Location);
            if (overIcon != _iconHovered)
            {
                _iconHovered = overIcon;
                Cursor = overIcon ? Cursors.Hand : Cursors.Default;
                Invalidate(Rectangle.Inflate(iconRect, 8, 6));
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_iconHovered)
            {
                _iconHovered = false;
                Cursor = Cursors.Default;
                Invalidate(Rectangle.Inflate(GetIconHitRect(), 8, 6));
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            var iconRect = GetIconHitRect();
            if (e.Button == MouseButtons.Left && e.Clicks == 1 && iconRect.Contains(e.Location))
            {
                AppIconClicked?.Invoke(PointToScreen(new Point(iconRect.Left, iconRect.Bottom + 2)));
                return;
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            PaintAeroGlassSurface(e.Graphics, ClientRectangle, _titleBase, _borderBase, _isWindowActive, drawDiagonalStreaks: true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Left glowing Windows 7 Command Prompt icon
            var hitRect = GetIconHitRect();
            int iconH = Math.Max(14, (int)Math.Round(Height * 0.50));
            int iconW = Math.Max(16, (int)Math.Round(iconH * 1.15));
            int iconY = (Height - iconH) / 2;
            DrawGlowingTerminalIcon(g, new Rectangle(hitRect.Left + 2, iconY, iconW, iconH), _iconHovered, _isWindowActive);

            // Windows 7 Aero title text with signature soft feathered white halo glow
            int textX = hitRect.Right + 6;
            int textW = Math.Max(40, Width - textX - RightReservedWidth);
            var textRect = new Rectangle(textX, 0, textW, Height);

            float brightness = _titleBase.GetBrightness();
            var textColor = brightness < 0.42f ? Color.White : _titleFg;
            var haloColor = brightness < 0.42f
                ? Color.FromArgb(140, 0, 0, 0)
                : Color.FromArgb(_isWindowActive ? 175 : 135, 255, 255, 255);

            using var font = new Font("Segoe UI", 9.25f, FontStyle.Regular);
            using var sf = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter
            };

            if (brightness >= 0.42f)
            {
                var measured = g.MeasureString(_titleText, font, textW, sf);
                int glowW = Math.Min(textW + 18, Math.Max(24, (int)Math.Ceiling(measured.Width) + 22));
                var glowBounds = new Rectangle(textRect.X - 8, 2, glowW, Math.Max(8, Height - 4));
                using var glowPath = new GraphicsPath();
                glowPath.AddEllipse(glowBounds);
                using var glowBrush = new PathGradientBrush(glowPath)
                {
                    CenterPoint = new PointF(glowBounds.X + glowBounds.Width * 0.45f, glowBounds.Y + glowBounds.Height * 0.5f),
                    CenterColor = Color.FromArgb(_isWindowActive ? 135 : 85, Color.White),
                    SurroundColors = [Color.FromArgb(0, Color.White)]
                };
                g.FillPath(glowBrush, glowPath);
            }

            using (var haloBrush = new SolidBrush(haloColor))
            {
                foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, 1) })
                {
                    var r = textRect;
                    r.Offset(dx, dy);
                    g.DrawString(_titleText, font, haloBrush, r, sf);
                }
            }

            using var fgBrush = new SolidBrush(textColor);
            g.DrawString(_titleText, font, fgBrush, textRect, sf);
        }

        private static void DrawGlowingTerminalIcon(Graphics g, Rectangle box, bool hovered, bool active)
        {
            var center = new PointF(box.X + box.Width / 2f, box.Y + box.Height / 2f);
            int haloRadius = Math.Max(10, (int)Math.Round(box.Height * (hovered ? 0.95 : 0.78)));
            DrawAeroGlyphHalo(g, center, Color.FromArgb(120, 220, 255), haloRadius, hovered ? 225 : active ? 140 : 85);

            var oldSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;

            // Mini glossy Win7 window emblem
            int barH = Math.Max(3, box.Height / 4);
            using var outerPen = new Pen(hovered ? Color.FromArgb(0x2B, 0x7A, 0xC9) : Color.FromArgb(0x1B, 0x32, 0x4B));
            using var innerBevel = new Pen(Color.FromArgb(200, 175, 230, 255));
            using var miniBar = new LinearGradientBrush(new Rectangle(box.X + 1, box.Y + 1, Math.Max(1, box.Width - 2), barH), Color.FromArgb(0x88, 0xCB, 0xFF), Color.FromArgb(0x2D, 0x74, 0xC4), LinearGradientMode.Vertical);
            using var screenBrush = new SolidBrush(Color.FromArgb(0x0B, 0x11, 0x1A));

            g.FillRectangle(screenBrush, box);
            g.FillRectangle(miniBar, box.X + 1, box.Y + 1, Math.Max(1, box.Width - 2), barH);
            g.DrawRectangle(outerPen, box.X, box.Y, box.Width - 1, box.Height - 1);
            g.DrawLine(innerBevel, box.X + 1, box.Y + 1, box.Right - 2, box.Y + 1);

            // Glowing >_ prompt inside mini terminal
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float sx = box.Width / 18f;
            float sy = box.Height / 16f;
            var glowPrompt = hovered ? Color.FromArgb(0x9E, 0xFF, 0xCF) : Color.FromArgb(0x5E, 0xF2, 0xA5);
            using var promptGlowPen = new Pen(Color.FromArgb(115, 94, 242, 165), 2.2f * sx);
            using var promptPen = new Pen(glowPrompt, 1.35f * sx);

            float px = box.X + 3.8f * sx;
            float py = box.Y + 7.6f * sy;
            PointF[] chevron = [new(px, py), new(px + 3f * sx, py + 2f * sy), new(px, py + 4f * sy)];
            g.DrawLines(promptGlowPen, chevron);
            g.DrawLines(promptPen, chevron);
            g.DrawLine(promptGlowPen, px + 4.8f * sx, py + 4f * sy, px + 8.8f * sx, py + 4f * sy);
            g.DrawLine(promptPen, px + 4.8f * sx, py + 4f * sy, px + 8.8f * sx, py + 4f * sy);

            g.SmoothingMode = oldSmooth;
        }
    }

    private sealed class AeroToolIconButton : Control
    {
        private readonly AeroToolIconKind _kind;
        private Color _titleBase = Color.FromArgb(0xD0, 0xDF, 0xEE);
        private Color _borderBase = Color.FromArgb(0x4D, 0x6C, 0x8F);
        private bool _hovered;
        private bool _pressed;

        public AeroToolIconButton(AeroToolIconKind kind)
        {
            _kind = kind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            TabStop = false;
            Size = new Size(26, 20);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        public void SetThemeColors(Color titleBase, Color borderBase)
        {
            _titleBase = titleBase;
            _borderBase = borderBase;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);

            using var clipPath = CreateBottomRoundedRectPath(rect, 3, roundBottomLeft: true, roundBottomRight: true);
            var oldClip = g.Clip;
            g.SetClip(clipPath);

            // Translucent Aero glass pill
            var baseAlpha = _pressed ? 170 : _hovered ? 195 : 85;
            var topGlow = _pressed
                ? Color.FromArgb(baseAlpha, BlendColor(_borderBase, Color.Black, 0.2f))
                : _hovered
                    ? Color.FromArgb(215, 225, 247, 255)
                    : Color.FromArgb(baseAlpha, Color.White);
            var botGlow = _pressed
                ? Color.FromArgb(baseAlpha, BlendColor(_borderBase, Color.Black, 0.35f))
                : _hovered
                    ? Color.FromArgb(200, 95, 195, 255)
                    : Color.FromArgb(75, _titleBase);

            using (var grad = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), topGlow, botGlow, LinearGradientMode.Vertical))
            {
                g.FillRectangle(grad, 0, 0, Width, Height);
            }

            if (_hovered && !_pressed)
            {
                var bloomColor = _kind == AeroToolIconKind.Settings
                    ? Color.FromArgb(120, 225, 255)
                    : Color.FromArgb(145, 235, 255);
                DrawRadialButtonGlow(g, rect, bloomColor, 225);
            }

            g.Clip = oldClip;

            using var outerPen = new Pen(_hovered ? Color.FromArgb(230, 80, 175, 235) : Color.FromArgb(120, BlendColor(_borderBase, Color.Black, 0.35f)));
            using var innerPen = new Pen(Color.FromArgb(_hovered ? 210 : 120, Color.White));
            g.DrawPath(outerPen, clipPath);
            g.DrawLine(innerPen, 1, 1, Width - 2, 1);

            float cx = Width / 2f;
            float cy = Height / 2f;
            float scale = Height / 20f;
            DrawAeroGlyphHalo(g, new PointF(cx, cy), Color.FromArgb(150, 235, 255), (int)Math.Round((_hovered ? 10 : 7) * scale), _hovered ? 210 : 75);

            var glyphColor = _hovered ? Color.White : Color.FromArgb(0x1D, 0x33, 0x4D);
            var shadowColor = Color.FromArgb(_hovered ? 160 : 80, _hovered ? Color.FromArgb(0x0B, 0x3D, 0x6B) : Color.White);

            if (_kind == AeroToolIconKind.Settings)
            {
                DrawGearGlyph(g, cx + 0.5f, cy + 0.5f, scale, shadowColor);
                DrawGearGlyph(g, cx, cy, scale, glyphColor);
            }
            else
            {
                DrawClearGlyph(g, cx + 0.5f, cy + 0.5f, scale, shadowColor);
                DrawClearGlyph(g, cx, cy, scale, glyphColor);
            }
        }

        private static void DrawGearGlyph(Graphics g, float cx, float cy, float scale, Color color)
        {
            using var pen = new Pen(color, 1.5f * scale);
            float r = 3.2f * scale;
            g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
            for (int i = 0; i < 8; i++)
            {
                double ang = i * Math.PI / 4.0;
                float x1 = cx + (float)(Math.Cos(ang) * 3.6 * scale);
                float y1 = cy + (float)(Math.Sin(ang) * 3.6 * scale);
                float x2 = cx + (float)(Math.Cos(ang) * 5.2 * scale);
                float y2 = cy + (float)(Math.Sin(ang) * 5.2 * scale);
                g.DrawLine(pen, x1, y1, x2, y2);
            }
        }

        private static void DrawClearGlyph(Graphics g, float cx, float cy, float scale, Color color)
        {
            using var pen = new Pen(color, 1.45f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, cx - 4.5f * scale, cy - 3.2f * scale, cx + 4.5f * scale, cy - 3.2f * scale);
            g.DrawLine(pen, cx - 4.5f * scale, cy, cx + 1.5f * scale, cy);
            g.DrawLine(pen, cx - 4.5f * scale, cy + 3.2f * scale, cx + 1.5f * scale, cy + 3.2f * scale);
            g.DrawLine(pen, cx + 2.2f * scale, cy + 0.8f * scale, cx + 5.0f * scale, cy + 3.6f * scale);
            g.DrawLine(pen, cx + 5.0f * scale, cy + 0.8f * scale, cx + 2.2f * scale, cy + 3.6f * scale);
        }
    }

    private sealed class AeroCaptionCluster : Control
    {
        private Color _titleBase = Color.FromArgb(0xD0, 0xDF, 0xEE);
        private Color _borderBase = Color.FromArgb(0x4D, 0x6C, 0x8F);
        private CaptionButtonKind _hovered = CaptionButtonKind.None;
        private CaptionButtonKind _pressed = CaptionButtonKind.None;
        private bool _isWindowActive = true;
        private bool _isMaximized;

        public event EventHandler? MinimizeClicked;
        public event EventHandler? MaximizeClicked;
        public event EventHandler? CloseClicked;
        public event EventHandler<CaptionButtonKind>? HoveredKindChanged;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsWindowActive
        {
            get => _isWindowActive;
            set { if (_isWindowActive != value) { _isWindowActive = value; Invalidate(); } }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsMaximized
        {
            get => _isMaximized;
            set { if (_isMaximized != value) { _isMaximized = value; Invalidate(); } }
        }

        public AeroCaptionCluster()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            TabStop = false;
            Size = new Size(104, 20);
            BackColor = Color.Transparent;
        }

        public void SetThemeColors(Color titleBase, Color borderBase)
        {
            _titleBase = titleBase;
            _borderBase = borderBase;
            Invalidate();
        }

        private int MinWidth => Math.Max(20, (int)Math.Round(Width * (29.0 / 104.0)));
        private int MaxWidth => MinWidth;
        private int CloseWidth => Math.Max(28, Width - MinWidth - MaxWidth);

        private Rectangle MinRect => new(0, 0, MinWidth, Height - 1);
        private Rectangle MaxRect => new(MinWidth, 0, MaxWidth, Height - 1);
        private Rectangle CloseRect => new(MinWidth + MaxWidth, 0, CloseWidth, Height - 1);

        private CaptionButtonKind HitTest(Point pt)
        {
            if (pt.Y < 0 || pt.Y >= Height) return CaptionButtonKind.None;
            if (pt.X >= 0 && pt.X < MinWidth) return CaptionButtonKind.Minimize;
            if (pt.X >= MinWidth && pt.X < MinWidth + MaxWidth) return CaptionButtonKind.Maximize;
            if (pt.X >= MinWidth + MaxWidth && pt.X < Width) return CaptionButtonKind.Close;
            return CaptionButtonKind.None;
        }

        private CaptionButtonKind DisplayKind(CaptionButtonKind kind)
            => kind == CaptionButtonKind.Maximize && _isMaximized ? CaptionButtonKind.Restore : kind;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var next = HitTest(e.Location);
            if (next != _hovered)
            {
                _hovered = next;
                HoveredKindChanged?.Invoke(this, DisplayKind(_hovered));
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hovered != CaptionButtonKind.None || _pressed != CaptionButtonKind.None)
            {
                _hovered = CaptionButtonKind.None;
                _pressed = CaptionButtonKind.None;
                HoveredKindChanged?.Invoke(this, CaptionButtonKind.None);
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = HitTest(e.Location);
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                var released = HitTest(e.Location);
                var wasPressed = _pressed;
                _pressed = CaptionButtonKind.None;
                Invalidate();

                if (released != CaptionButtonKind.None && released == wasPressed)
                {
                    switch (released)
                    {
                        case CaptionButtonKind.Minimize:
                            MinimizeClicked?.Invoke(this, EventArgs.Empty);
                            break;
                        case CaptionButtonKind.Maximize:
                            MaximizeClicked?.Invoke(this, EventArgs.Empty);
                            break;
                        case CaptionButtonKind.Close:
                            CloseClicked?.Invoke(this, EventArgs.Empty);
                            break;
                    }
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var fullRect = new Rectangle(0, 0, Width - 1, Height - 1);
            using var outerPath = CreateBottomRoundedRectPath(fullRect, 3, roundBottomLeft: true, roundBottomRight: true);

            var oldClip = g.Clip;
            g.SetClip(outerPath);

            PaintAeroCell(g, MinRect, CaptionButtonKind.Minimize);
            PaintAeroCell(g, MaxRect, CaptionButtonKind.Maximize);
            PaintAeroCell(g, CloseRect, CaptionButtonKind.Close);

            // Crisp Aero button separators
            var divColor = Color.FromArgb(_isWindowActive ? 155 : 100, BlendColor(_borderBase, Color.Black, 0.45f));
            using var divPen = new Pen(divColor);
            using var divHighlight = new Pen(Color.FromArgb(115, Color.White));
            g.DrawLine(divPen, MinWidth, 0, MinWidth, Height - 1);
            g.DrawLine(divHighlight, MinWidth + 1, 1, MinWidth + 1, Height - 2);
            g.DrawLine(divPen, MinWidth + MaxWidth, 0, MinWidth + MaxWidth, Height - 1);
            g.DrawLine(divHighlight, MinWidth + MaxWidth + 1, 1, MinWidth + MaxWidth + 1, Height - 2);

            g.Clip = oldClip;

            // Cluster outer dark glass border + bright inner rim
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var outerBorder = new Pen(Color.FromArgb(_isWindowActive ? 195 : 130, BlendColor(_borderBase, Color.Black, 0.48f)));
            g.DrawPath(outerBorder, outerPath);

            var innerRect = new Rectangle(1, 0, Width - 3, Height - 2);
            using var innerPath = CreateBottomRoundedRectPath(innerRect, 2, roundBottomLeft: true, roundBottomRight: true);
            using var innerRim = new Pen(Color.FromArgb(150, Color.White));
            g.DrawPath(innerRim, innerPath);
        }

        private void PaintAeroCell(Graphics g, Rectangle cell, CaptionButtonKind kind)
        {
            bool isHovered = _hovered == kind;
            bool isPressed = _pressed == kind;
            bool isClose = kind == CaptionButtonKind.Close;
            int splitY = Math.Max(1, cell.Height / 2);

            if (isClose)
            {
                var topA = isPressed ? Color.FromArgb(230, 175, 45, 38)
                    : isHovered ? Color.FromArgb(245, 255, 148, 134)
                    : Color.FromArgb(_isWindowActive ? 215 : 140, 232, 132, 122);
                var topB = isPressed ? Color.FromArgb(235, 145, 28, 22)
                    : isHovered ? Color.FromArgb(245, 236, 72, 56)
                    : Color.FromArgb(_isWindowActive ? 215 : 140, 206, 76, 66);
                var botA = isPressed ? Color.FromArgb(240, 120, 18, 14)
                    : isHovered ? Color.FromArgb(250, 214, 34, 22)
                    : Color.FromArgb(_isWindowActive ? 225 : 150, 182, 42, 34);
                var botB = isPressed ? Color.FromArgb(240, 140, 24, 18)
                    : isHovered ? Color.FromArgb(250, 240, 68, 44)
                    : Color.FromArgb(_isWindowActive ? 225 : 150, 198, 62, 50);

                using (var topBrush = new LinearGradientBrush(new Rectangle(cell.X, 0, cell.Width, splitY), topA, topB, LinearGradientMode.Vertical))
                    g.FillRectangle(topBrush, cell.X, 0, cell.Width, splitY);
                using (var botBrush = new LinearGradientBrush(new Rectangle(cell.X, splitY, cell.Width, cell.Height - splitY), botA, botB, LinearGradientMode.Vertical))
                    g.FillRectangle(botBrush, cell.X, splitY, cell.Width, cell.Height - splitY);

                if (isHovered && !isPressed)
                {
                    DrawRadialButtonGlow(g, cell, Color.FromArgb(255, 165, 110), 235);
                }
            }
            else
            {
                var topA = isPressed ? Color.FromArgb(225, 115, 155, 195)
                    : isHovered ? Color.FromArgb(235, 235, 250, 255)
                    : Color.FromArgb(_isWindowActive ? 145 : 95, 255, 255, 255);
                var topB = isPressed ? Color.FromArgb(225, 92, 134, 178)
                    : isHovered ? Color.FromArgb(230, 182, 228, 255)
                    : Color.FromArgb(_isWindowActive ? 85 : 55, 230, 242, 255);
                var botA = isPressed ? Color.FromArgb(235, 65, 112, 162)
                    : isHovered ? Color.FromArgb(240, 118, 202, 250)
                    : Color.FromArgb(_isWindowActive ? 95 : 65, BlendColor(_titleBase, _borderBase, 0.3f));
                var botB = isPressed ? Color.FromArgb(235, 85, 138, 190)
                    : isHovered ? Color.FromArgb(245, 172, 232, 255)
                    : Color.FromArgb(_isWindowActive ? 120 : 75, BlendColor(_titleBase, Color.White, 0.2f));

                using (var topBrush = new LinearGradientBrush(new Rectangle(cell.X, 0, cell.Width, splitY), topA, topB, LinearGradientMode.Vertical))
                    g.FillRectangle(topBrush, cell.X, 0, cell.Width, splitY);
                using (var botBrush = new LinearGradientBrush(new Rectangle(cell.X, splitY, cell.Width, cell.Height - splitY), botA, botB, LinearGradientMode.Vertical))
                    g.FillRectangle(botBrush, cell.X, splitY, cell.Width, cell.Height - splitY);

                if (isHovered && !isPressed)
                {
                    DrawRadialButtonGlow(g, cell, Color.FromArgb(140, 235, 255), 230);
                }
            }

            // Inner glowing border highlight on hovered button
            if (isHovered)
            {
                using var hoverRim = new Pen(isClose ? Color.FromArgb(215, 255, 205, 195) : Color.FromArgb(220, 185, 242, 255));
                int rimRightPad = isClose ? 4 : 3;
                g.DrawRectangle(hoverRim, cell.X + 1, 1, Math.Max(1, cell.Width - rimRightPad), Math.Max(1, cell.Height - 2));
            }

            // Draw crisp Aero glyph with dark contrast outline + bright glow halo
            int cx = cell.X + cell.Width / 2;
            int cy = cell.Height / 2;
            float scale = Height / 20f;
            var actualKind = DisplayKind(kind);

            if (isHovered || isClose)
            {
                var haloCol = isClose ? Color.FromArgb(255, 220, 210) : Color.FromArgb(175, 240, 255);
                DrawAeroGlyphHalo(g, new PointF(cx, cy), haloCol, (int)Math.Round((isHovered ? 10 : 7) * scale), isHovered ? 205 : 90);
            }

            var outlineColor = Color.FromArgb(isClose ? 175 : 155, 16, 30, 48);
            var glyphColor = Color.White;

            DrawGlyph(g, actualKind, cx, cy + 1, scale, outlineColor, 2.3f * scale);
            DrawGlyph(g, actualKind, cx, cy, scale, glyphColor, 1.5f * scale);
        }

        private static void DrawGlyph(Graphics g, CaptionButtonKind kind, int cx, int cy, float scale, Color color, float stroke)
        {
            var prevSmooth = g.SmoothingMode;
            using var pen = new Pen(color, stroke);
            int s4 = Math.Max(3, (int)Math.Round(4 * scale));
            int s5 = Math.Max(4, (int)Math.Round(5 * scale));
            int s3 = Math.Max(2, (int)Math.Round(3 * scale));
            int s2 = Math.Max(2, (int)Math.Round(2 * scale));

            switch (kind)
            {
                case CaptionButtonKind.Minimize:
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawLine(pen, cx - s4, cy + s3, cx + s4, cy + s3);
                    break;
                case CaptionButtonKind.Maximize:
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawRectangle(pen, cx - s4, cy - s4, s4 * 2, s4 * 2 - 1);
                    g.DrawLine(pen, cx - s4, cy - s3, cx + s4, cy - s3);
                    break;
                case CaptionButtonKind.Restore:
                    g.SmoothingMode = SmoothingMode.None;
                    g.DrawRectangle(pen, cx - s2, cy - s4, s5 + 1, s5);
                    g.DrawRectangle(pen, cx - s5, cy - 1, s5 + 1, s5);
                    break;
                case CaptionButtonKind.Close:
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, cx - s4, cy - s4, cx + s4, cy + s4);
                    g.DrawLine(pen, cx + s4, cy - s4, cx - s4, cy + s4);
                    break;
            }
            g.SmoothingMode = prevSmooth;
        }
    }
}
