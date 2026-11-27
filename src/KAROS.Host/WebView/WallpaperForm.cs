using System.Text.Json;
using KAROS.Core.Models;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Host.Desktop;
using KAROS.Host.Diagnostics;
using KAROS.Host.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KAROS.Host.WebView;

/// <summary>
/// Native desktop wallpaper window hosting a single sandboxed WebView2 instance.
/// Attaches behind Windows desktop icons via IDesktopHostBackend and handles Explorer recovery.
/// </summary>
public sealed class WallpaperForm : Form
{
    private const string LocalAppOrigin = "https://karos.local";
    private const string LocalAssetsOrigin = "https://karos-assets.local";

    private readonly AppPaths _paths;
    private readonly IDesktopHostBackend _desktopBackend;
    private readonly MonitorManager _monitorManager;
    private readonly CrashLogger _logger;
    private readonly bool _safeMode;
    private readonly uint _taskbarCreatedMessage;

    private readonly WebView2 _webView;
    private readonly System.Windows.Forms.Timer _healthTimer;
    private CoreWebView2Environment? _webViewEnvironment;
    private bool _webViewReady;
    private DateTimeOffset _webViewReadyAtUtc = DateTimeOffset.MaxValue;
    private bool _isSuspended;
    private bool _isWebViewProcessSuspended;
    private bool _isTerminalBlurActive;
    private DesktopHostStatus _status = new();
    private string? _pendingStateJson;
    private readonly System.Windows.Forms.Timer _deepSuspendTimer;

    public event Action<DesktopHostStatus>? AttachmentStatusChanged;
    public event Action<ValidatedIpcMessage>? RendererActionReceived;
    public event Action? RendererReady;

    public DesktopHostStatus CurrentStatus => _status;
    public bool IsWebViewReady => _webViewReady;
    public bool IsTerminalBlurActive => _isTerminalBlurActive;

    public WallpaperForm(
        AppPaths paths,
        IDesktopHostBackend desktopBackend,
        MonitorManager monitorManager,
        CrashLogger logger,
        bool safeMode = false)
    {
        _paths = paths;
        _desktopBackend = desktopBackend;
        _monitorManager = monitorManager;
        _logger = logger;
        _safeMode = safeMode;
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x00, 0x00, 0xAA);
        Text = "KAROS Wallpaper Host";

        var primary = _monitorManager.GetPrimaryDisplay();
        Bounds = _safeMode
            ? new Rectangle(primary.WorkingArea.Left + 80, primary.WorkingArea.Top + 60, 1024, 680)
            : primary.Bounds;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(0x00, 0x00, 0xAA),
        };
        Controls.Add(_webView);

        _healthTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _healthTimer.Tick += (_, _) => VerifyDesktopAttachmentHealth();

        _deepSuspendTimer = new System.Windows.Forms.Timer { Interval = 3500 };
        _deepSuspendTimer.Tick += (_, _) =>
        {
            _deepSuspendTimer.Stop();
            if (_isSuspended && _webViewReady && _webView.CoreWebView2 is not null && !_isWebViewProcessSuspended)
            {
                try
                {
                    _isWebViewProcessSuspended = true;
                    _ = _webView.CoreWebView2.TrySuspendAsync();
                }
                catch { }
            }
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= unchecked((int)NativeMethods.WS_EX_TOOLWINDOW);
            if (!_safeMode)
            {
                cp.ExStyle |= unchecked((int)NativeMethods.WS_EX_NOACTIVATE);
            }
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => !_safeMode;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        NativeMethods.DisableRoundedCorners(Handle);

        if (!_safeMode)
        {
            if (!AttachToDesktopOrAbort())
            {
                return;
            }
            _healthTimer.Start();
        }
        else
        {
            _status = new DesktopHostStatus
            {
                IsAttached = false,
                SafeMode = true,
                Topology = "SafeModePreview",
                WallpaperHandle = Handle.ToInt64(),
                DiagnosticMessage = "Running in safe mode (--safe) without desktop attachment."
            };
            AttachmentStatusChanged?.Invoke(_status);
        }

        _ = InitializeWebViewAsync();
    }

    public bool AttachToDesktopOrAbort()
    {
        var primary = _monitorManager.GetPrimaryDisplay();
        _status = _desktopBackend.Attach(Handle, primary.Bounds);
        AttachmentStatusChanged?.Invoke(_status);

        if (!_status.IsAttached)
        {
            _logger.Error($"Desktop attachment failed: {_status.DiagnosticMessage}");
            MessageBox.Show(
                $"KAROS could not attach to the Windows desktop wallpaper layer.\n\n" +
                $"Topology: {_status.Topology}\n" +
                $"Details: {_status.DiagnosticMessage}\n\n" +
                $"KAROS refuses to run as a floating desktop-blocking window.\n" +
                $"You can run 'KAROS.exe --safe' for safe-mode diagnostics.",
                "KAROS Desktop Integration Failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
            return false;
        }

        _logger.Info($"Desktop attached successfully: {_status.DiagnosticMessage}");
        return true;
    }

    public void UpdateDisplayBounds()
    {
        if (_safeMode) return;
        var primary = _monitorManager.GetPrimaryDisplay();
        _desktopBackend.EnsureZOrderAndBounds(Handle, primary.Bounds);
    }

    public void VerifyDesktopAttachmentHealth()
    {
        if (_safeMode || _isSuspended) return;

        if (!_desktopBackend.IsAttachedHierarchyHealthy(Handle))
        {
            _logger.Warn("Desktop hierarchy changed or Explorer restarted; attempting reattachment...");
            if (_desktopBackend is WindowsDesktopBackend winBackend)
            {
                winBackend.NotifyExplorerRestarted();
            }
            var primary = _monitorManager.GetPrimaryDisplay();
            _status = _desktopBackend.Attach(Handle, primary.Bounds);
            AttachmentStatusChanged?.Invoke(_status);
            _logger.Info($"Reattachment result: attached={_status.IsAttached}, {_status.DiagnosticMessage}");
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            _paths.EnsureDirectoriesExist();
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-background-timer-throttling=false"
            };
            _webViewEnvironment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _paths.WebViewDataDirectory,
                options: options);

            await _webView.EnsureCoreWebView2Async(_webViewEnvironment);
            var core = _webView.CoreWebView2;

            // Re-assert desktop Z-order and WebView bounds once Chromium child HWND exists
            BeginInvoke(() =>
            {
                _webView.Bounds = ClientRectangle;
                UpdateDisplayBounds();
            });

            // Lock down WebView2 so it cannot act like an open browser
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = true;

            var rendererDir = Path.Combine(AppContext.BaseDirectory, "renderer");
            if (!Directory.Exists(rendererDir))
            {
                throw new DirectoryNotFoundException($"Renderer assets directory not found at '{rendererDir}'.");
            }

            core.SetVirtualHostNameToFolderMapping(
                "karos.local",
                rendererDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.SetVirtualHostNameToFolderMapping(
                "karos-assets.local",
                _paths.WallpapersDirectory,
                CoreWebView2HostResourceAccessKind.Allow);

            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith(LocalAppOrigin, StringComparison.OrdinalIgnoreCase) &&
                    !args.Uri.StartsWith(LocalAssetsOrigin, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.Warn($"Blocked external navigation attempt: {args.Uri}");
                    args.Cancel = true;
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
            };

            core.WebMessageReceived += (_, args) =>
            {
                var raw = args.WebMessageAsJson;
                // WebMessageAsJson wraps string messages as JSON string or passes JSON object directly.
                if (raw.StartsWith('"'))
                {
                    raw = JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
                }

                if (!IpcValidator.TryParse(raw, out var validated, out var err) || validated is null)
                {
                    _logger.Warn($"Rejected invalid renderer IPC: {err}");
                    return;
                }

                if (validated.Action == "rendererReady")
                {
                    _webViewReady = true;
                    _webViewReadyAtUtc = DateTimeOffset.UtcNow;
                    if (!string.IsNullOrEmpty(_pendingStateJson))
                    {
                        PostMessageToRenderer("syncState", _pendingStateJson);
                        _pendingStateJson = null;
                    }
                    PostMessageToRenderer("setBlur", JsonSerializer.Serialize(new { active = _isTerminalBlurActive }));
                    BeginInvoke(() =>
                    {
                        _webView.Bounds = ClientRectangle;
                        UpdateDisplayBounds();
                        _logger.Info($"Renderer ready: FormBounds={Bounds}, WebViewBounds={_webView.Bounds}, Visible={Visible}");
                    });
                    RendererReady?.Invoke();
                    return;
                }

                RendererActionReceived?.Invoke(validated);
            };

            core.Navigate($"{LocalAppOrigin}/index.html");
        }
        catch (Exception ex)
        {
            _logger.Error("WebView2 initialization failed.", ex);
            MessageBox.Show(
                $"KAROS could not initialize the embedded WebView2 renderer.\n\n" +
                $"Make sure Microsoft Edge WebView2 Runtime is installed.\n\nDetails: {ex.Message}",
                "KAROS WebView2 Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    public void SendStateJson(string stateJson)
    {
        if (!_webViewReady || _webView.CoreWebView2 is null)
        {
            _pendingStateJson = stateJson;
            return;
        }
        PostMessageToRenderer("syncState", stateJson);
    }

    public void SetTerminalBlur(bool active)
    {
        _isTerminalBlurActive = active;
        if (_webViewReady)
        {
            PostMessageToRenderer("setBlur", JsonSerializer.Serialize(new { active }));
        }
    }

    public void SetSuspended(bool suspended, string reason)
    {
        if (_isSuspended == suspended) return;
        _isSuspended = suspended;
        if (!_webViewReady || _webView.CoreWebView2 is null) return;

        // Always pause/resume JS animation loops immediately
        PostMessageToRenderer("setSuspended", JsonSerializer.Serialize(new { suspended, reason }));

        if (suspended)
        {
            // Never deep-suspend WebView2 during the initial 3s paint window, and delay process suspension
            // briefly so quick window switching never blanks the desktop surface.
            bool immediateDeep = reason.Contains("Lock", StringComparison.OrdinalIgnoreCase) ||
                                 reason.Contains("Sleep", StringComparison.OrdinalIgnoreCase) ||
                                 reason.Contains("Display", StringComparison.OrdinalIgnoreCase);

            if (immediateDeep && (DateTimeOffset.UtcNow - _webViewReadyAtUtc).TotalSeconds > 2)
            {
                _deepSuspendTimer.Stop();
                try
                {
                    _isWebViewProcessSuspended = true;
                    _ = _webView.CoreWebView2.TrySuspendAsync();
                }
                catch { }
            }
            else
            {
                _deepSuspendTimer.Stop();
                _deepSuspendTimer.Start();
            }
        }
        else
        {
            _deepSuspendTimer.Stop();
            try
            {
                if (_isWebViewProcessSuspended)
                {
                    _webView.CoreWebView2.Resume();
                    _isWebViewProcessSuspended = false;
                }
                PostMessageToRenderer("setBlur", JsonSerializer.Serialize(new { active = _isTerminalBlurActive }));
                UpdateDisplayBounds();
            }
            catch (Exception ex)
            {
                _logger.Warn($"WebView2 resume notice ({reason}): {ex.Message}");
            }
        }
    }

    public void ForwardPointerEvent(string kind, int clientX, int clientY, int delta = 0)
    {
        if (!_webViewReady) return;
        PostMessageToRenderer("pointerInput", JsonSerializer.Serialize(new { kind, x = clientX, y = clientY, delta }));
    }

    private void PostMessageToRenderer(string type, string payloadJson)
    {
        if (_webView.CoreWebView2 is null || IsDisposed) return;
        try
        {
            var envelope = $"{{\"type\":\"{type}\",\"payload\":{payloadJson}}}";
            _webView.CoreWebView2.PostWebMessageAsJson(envelope);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to post message '{type}' to renderer: {ex.Message}");
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0 && !_safeMode)
        {
            _logger.Info("TaskbarCreated received (Explorer restart); reattaching wallpaper.");
            BeginInvoke(VerifyDesktopAttachmentHealth);
        }
        else if ((m.Msg == NativeMethods.WM_DISPLAYCHANGE || m.Msg == NativeMethods.WM_DPICHANGED) && !_safeMode)
        {
            BeginInvoke(UpdateDisplayBounds);
        }
        else if (m.Msg == NativeMethods.WM_MOUSEACTIVATE && !_safeMode)
        {
            m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _healthTimer.Stop();
        _deepSuspendTimer.Stop();
        _healthTimer.Dispose();
        _deepSuspendTimer.Dispose();
        if (!_safeMode)
        {
            _desktopBackend.Detach(Handle);
        }
        base.OnFormClosing(e);
    }
}
