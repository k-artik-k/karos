using KAROS.Host.Win32;

namespace KAROS.Host.Input;

/// <summary>
/// Transparent layered hit-test overlay restricted strictly via SetWindowRgn to interactive
/// widget regions (Calendar + To-do). Everything outside its HRGN passes straight through to Explorer.
/// Also provides a native classic inline input popup for adding or editing To-do items.
/// </summary>
public sealed class WidgetInputOverlay : Form
{
    private Rectangle _screenBounds;
    private IReadOnlyList<Rectangle> _interactiveRects = [];
    private InlineTaskPromptForm? _activeInlinePrompt;

    public event Action<string, int, int, int>? PointerForwarded;
    public event Action<string>? InlineAddSubmitted;
    public event Action<long, string>? InlineEditSubmitted;

    public IReadOnlyList<Rectangle> InteractiveScreenRects =>
        _interactiveRects
            .Select(r => new Rectangle(_screenBounds.Left + r.Left, _screenBounds.Top + r.Top, r.Width, r.Height))
            .ToArray();

    public WidgetInputOverlay(Rectangle primaryBounds)
    {
        _screenBounds = primaryBounds;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = primaryBounds;
        BackColor = Color.Black;
        Text = "KAROS Widget Input Overlay";
        SetStyle(ControlStyles.StandardDoubleClick, false);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= unchecked((int)(
                NativeMethods.WS_EX_LAYERED |
                NativeMethods.WS_EX_TOOLWINDOW |
                NativeMethods.WS_EX_NOACTIVATE));
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // 1/255 alpha is visually imperceptible while still participating in Win32 region hit-testing
        NativeMethods.SetLayeredWindowAttributes(Handle, 0, 1, NativeMethods.LWA_ALPHA);
        ApplyInteractiveRegion([]);
        SyncZOrder();
    }

    public void UpdateDisplayBounds(Rectangle primaryBounds)
    {
        _screenBounds = primaryBounds;
        Bounds = primaryBounds;
        ApplyInteractiveRegion(_interactiveRects);
        SyncZOrder();
    }

    public void ApplyInteractiveRegion(IReadOnlyList<Rectangle> clientRects)
    {
        _interactiveRects = clientRects;
        if (!IsHandleCreated) return;

        if (clientRects.Count == 0)
        {
            var empty = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            if (NativeMethods.SetWindowRgn(Handle, empty, true) == 0)
            {
                NativeMethods.DeleteObject(empty);
            }
            return;
        }

        IntPtr combined = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        foreach (var r in clientRects)
        {
            if (r.Width <= 0 || r.Height <= 0) continue;
            IntPtr part = NativeMethods.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            NativeMethods.CombineRgn(combined, combined, part, NativeMethods.RGN_OR);
            NativeMethods.DeleteObject(part);
        }

        // SetWindowRgn takes ownership of the region handle on success
        if (NativeMethods.SetWindowRgn(Handle, combined, true) == 0)
        {
            NativeMethods.DeleteObject(combined);
        }
    }

    public void SyncZOrder()
    {
        if (!IsHandleCreated || !Visible) return;

        var fg = NativeMethods.GetForegroundWindow();
        var fgClass = NativeMethods.GetClassNameSafe(fg);
        bool desktopFocused = string.Equals(fgClass, "Progman", StringComparison.Ordinal) ||
                              string.Equals(fgClass, "WorkerW", StringComparison.Ordinal);

        NativeMethods.SetWindowPos(
            Handle,
            desktopFocused ? NativeMethods.HWND_TOP : NativeMethods.HWND_BOTTOM,
            _screenBounds.Left,
            _screenBounds.Top,
            _screenBounds.Width,
            _screenBounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    public void ShowInlineTaskInput(Rectangle clientAnchor, long? editTaskId, string initialText)
    {
        var screenAnchor = new Rectangle(
            _screenBounds.Left + clientAnchor.Left,
            _screenBounds.Top + clientAnchor.Top,
            Math.Max(220, clientAnchor.Width),
            Math.Clamp(clientAnchor.Height, 26, 36));

        ShowInlinePromptAtScreenRect(screenAnchor, initialText, text =>
        {
            if (editTaskId.HasValue)
            {
                InlineEditSubmitted?.Invoke(editTaskId.Value, text);
            }
            else
            {
                InlineAddSubmitted?.Invoke(text);
            }
        });
    }

    public void ShowInlinePromptAtScreenRect(Rectangle screenAnchor, string initialText, Action<string> onSubmit)
    {
        _activeInlinePrompt?.Close();
        _activeInlinePrompt?.Dispose();

        _activeInlinePrompt = new InlineTaskPromptForm(screenAnchor, initialText, onSubmit);
        _activeInlinePrompt.Show();
        _activeInlinePrompt.Activate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            PointerForwarded?.Invoke("click", e.X, e.Y, 0);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        PointerForwarded?.Invoke("wheel", e.X, e.Y, e.Delta);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _activeInlinePrompt?.Close();
        _activeInlinePrompt?.Dispose();
        base.OnFormClosing(e);
    }

    private sealed class InlineTaskPromptForm : Form
    {
        private readonly TextBox _textBox;
        private readonly Action<string> _onSubmit;
        private bool _submitted;

        public InlineTaskPromptForm(Rectangle screenBounds, string initialText, Action<string> onSubmit)
        {
            _onSubmit = onSubmit;
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Bounds = screenBounds;
            BackColor = Color.FromArgb(0x4D, 0x6C, 0x8F);
            Padding = new Padding(2);

            _textBox = new TextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 10.5f, FontStyle.Regular),
                BackColor = Color.White,
                ForeColor = Color.FromArgb(0x11, 0x18, 0x27),
                Text = initialText
            };

            _textBox.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    Commit();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    Close();
                }
            };

            Controls.Add(_textBox);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            NativeMethods.DisableRoundedCorners(Handle);
            _textBox.Focus();
            _textBox.SelectAll();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!_submitted && !IsDisposed)
            {
                BeginInvoke(Close);
            }
        }

        private void Commit()
        {
            if (_submitted) return;
            _submitted = true;
            var value = _textBox.Text.Trim();
            if (!string.IsNullOrEmpty(value))
            {
                _onSubmit(value);
            }
            Close();
        }
    }
}
