using KAROS.Core.Commands;
using KAROS.Core.Services;
using KAROS.Host.Desktop;
using KAROS.Host.Services;
using KAROS.Host.Win32;

namespace KAROS.Host.Windows;

/// <summary>
/// Windows 7-themed classic command terminal with square corners, classic 3D beveled frame,
/// custom Win7 caption buttons, kartik@karos:$ prompt, Tab autocomplete, and persistent history.
/// </summary>
public sealed class TerminalForm : Form
{
    private const int TitleBarHeight = 30;
    private const int FramePadding = 5;
    private const int ResizeGripSize = 6;

    private readonly KarosRuntimeController _controller;
    private readonly CommandRegistry _registry;
    private readonly ICommandEnvironment _commandEnv;
    private readonly MonitorManager _monitorManager;

    private readonly Panel _titleBar;
    private readonly Label _titleLabel;
    private readonly CaptionButton _minBtn;
    private readonly CaptionButton _maxBtn;
    private readonly CaptionButton _closeBtn;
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
        Padding = new Padding(FramePadding);

        _titleBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = TitleBarHeight,
            Padding = new Padding(6, 3, 4, 3)
        };

        _titleLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "karos",
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
            Font = new Font("Segoe UI", 9f, FontStyle.Regular),
            AutoEllipsis = true
        };

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = Padding.Empty,
            Padding = new Padding(0, 1, 0, 0),
            BackColor = Color.Transparent
        };

        _minBtn = CreateCaptionButton(CaptionButtonKind.Minimize, "Minimize");
        _maxBtn = CreateCaptionButton(CaptionButtonKind.Maximize, "Maximize");
        _closeBtn = CreateCaptionButton(CaptionButtonKind.Close, "Close");

        _minBtn.Click += (_, _) => MinimizeToBackground();
        _maxBtn.Click += (_, _) => ToggleMaximize();
        _closeBtn.Click += (_, _) => Close();

        btnPanel.Controls.Add(_minBtn);
        btnPanel.Controls.Add(_maxBtn);
        btnPanel.Controls.Add(_closeBtn);

        _titleBar.Controls.Add(_titleLabel);
        _titleBar.Controls.Add(btnPanel);

        _titleBar.MouseDown += TitleBar_MouseDown;
        _titleLabel.MouseDown += TitleBar_MouseDown;
        _titleBar.DoubleClick += (_, _) => ToggleMaximize();
        _titleLabel.DoubleClick += (_, _) => ToggleMaximize();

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
        _titleBar.BackColor = titleBg;
        _titleLabel.ForeColor = titleFg;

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
        _titleLabel.Text = host;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        NativeMethods.DisableRoundedCorners(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // Windows 7 Basic / Classic crisp 3D outer window frame
        var g = e.Graphics;
        var r = ClientRectangle;
        var borderBase = ParseColorOrDefault(_controller.Settings.Terminal.BorderColor, Color.FromArgb(0x4D, 0x6C, 0x8F));
        var innerFrame = ControlPaint.Light(borderBase, 0.45f);

        using var outerDark = new Pen(Color.FromArgb(0x2B, 0x3E, 0x54));
        using var innerHighlight = new Pen(Color.FromArgb(0xF5, 0xF9, 0xFF));
        using var midFrame = new Pen(innerFrame, 2);
        using var bodyHairline = new Pen(Color.FromArgb(0x55, 0x6E, 0x8A));

        g.DrawRectangle(outerDark, 0, 0, r.Width - 1, r.Height - 1);
        g.DrawRectangle(innerHighlight, 1, 1, r.Width - 3, r.Height - 3);
        g.DrawRectangle(midFrame, 2, 2, r.Width - 5, r.Height - 5);
        g.DrawRectangle(bodyHairline, FramePadding - 1, FramePadding - 1, r.Width - FramePadding * 2 + 1, r.Height - FramePadding * 2 + 1);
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
            _maxBtn.Kind = CaptionButtonKind.Maximize;
        }
        else
        {
            _restoreBounds = Bounds;
            _isCustomMaximized = true;
            Bounds = screen.WorkingArea;
            _maxBtn.Kind = CaptionButtonKind.Restore;
        }
        _maxBtn.Invalidate();
        Invalidate();
    }

    private void TitleBar_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Clicks == 1 && !_isCustomMaximized)
        {
            NativeMethods.ReleaseCapture();
            NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, new IntPtr(NativeMethods.HTCAPTION), IntPtr.Zero);
        }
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

    private CaptionButton CreateCaptionButton(CaptionButtonKind kind, string tooltip)
    {
        var btn = new CaptionButton(kind);
        _toolTip.SetToolTip(btn, tooltip);
        return btn;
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
            _monoFont?.Dispose();
            _promptBoldFont?.Dispose();
            _hintFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    private enum CaptionButtonKind { Minimize, Maximize, Restore, Close }

    private sealed class CaptionButton : Control
    {
        private bool _hovered;
        private bool _pressed;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public CaptionButtonKind Kind { get; set; }

        public CaptionButton(CaptionButtonKind kind)
        {
            Kind = kind;
            TabStop = false;
            Size = kind == CaptionButtonKind.Close ? new Size(34, 21) : new Size(26, 21);
            Margin = new Padding(2, 0, 0, 0);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);

            Color fill;
            Color glyphColor = Color.FromArgb(0x1E, 0x2B, 0x3C);

            if (Kind == CaptionButtonKind.Close)
            {
                fill = _pressed
                    ? Color.FromArgb(0xB5, 0x2B, 0x24)
                    : _hovered
                        ? Color.FromArgb(0xE0, 0x43, 0x3B)
                        : Color.FromArgb(0xD3, 0x5B, 0x54);
                glyphColor = Color.White;
            }
            else
            {
                fill = _pressed
                    ? Color.FromArgb(0xB6, 0xCE, 0xEA)
                    : _hovered
                        ? Color.FromArgb(0xEE, 0xF5, 0xFD)
                        : Color.FromArgb(0xDB, 0xE7, 0xF5);
            }

            using var bgBrush = new SolidBrush(fill);
            g.FillRectangle(bgBrush, 0, 0, Width, Height);

            using var borderPen = new Pen(Kind == CaptionButtonKind.Close ? Color.FromArgb(0x8C, 0x2B, 0x26) : Color.FromArgb(0x74, 0x8F, 0xB0));
            using var highlightPen = new Pen(Color.FromArgb(180, Color.White));
            g.DrawRectangle(borderPen, r);
            g.DrawLine(highlightPen, 1, 1, Width - 2, 1);

            using var glyphPen = new Pen(glyphColor, 1.5f);
            int cx = Width / 2;
            int cy = Height / 2;

            switch (Kind)
            {
                case CaptionButtonKind.Minimize:
                    g.DrawLine(glyphPen, cx - 4, cy + 3, cx + 4, cy + 3);
                    break;
                case CaptionButtonKind.Maximize:
                    g.DrawRectangle(glyphPen, cx - 4, cy - 4, 8, 8);
                    g.DrawLine(glyphPen, cx - 4, cy - 3, cx + 4, cy - 3);
                    break;
                case CaptionButtonKind.Restore:
                    g.DrawRectangle(glyphPen, cx - 2, cy - 4, 6, 6);
                    g.DrawRectangle(glyphPen, cx - 5, cy - 1, 6, 6);
                    break;
                case CaptionButtonKind.Close:
                    g.DrawLine(glyphPen, cx - 4, cy - 4, cx + 4, cy + 4);
                    g.DrawLine(glyphPen, cx + 4, cy - 4, cx - 4, cy + 4);
                    break;
            }
        }
    }
}
