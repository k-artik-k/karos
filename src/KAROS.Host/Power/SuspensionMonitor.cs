using System.Diagnostics;
using System.Runtime.InteropServices;
using KAROS.Core.Models;
using KAROS.Host.Desktop;
using KAROS.Host.Diagnostics;
using KAROS.Host.Win32;

namespace KAROS.Host.Power;

public sealed record SuspensionState(bool IsSuspended, string Reason, double LastResumeMs);

/// <summary>
/// Suspends wallpaper rendering when the desktop is covered (fullscreen / maximized),
/// Windows is locked, the display switches off, or the system enters sleep/hibernation.
/// </summary>
public sealed class SuspensionMonitor : NativeWindow, IDisposable
{
    private readonly Func<PerformanceSettings> _getPerfSettings;
    private readonly MonitorManager _monitorManager;
    private readonly CrashLogger _logger;
    private readonly HashSet<IntPtr> _ignoredOwnHandles = [];
    private readonly System.Windows.Forms.Timer _occlusionTimer;

    private IntPtr _displayPowerNotifyHandle;
    private IntPtr _monitorPowerNotifyHandle;
    private bool _wtsRegistered;

    private bool _sessionLocked;
    private bool _systemSleeping;
    private bool _displayOff;
    private bool _occludedByWindow;
    private string _occlusionReason = string.Empty;

    public SuspensionState CurrentState { get; private set; } = new(false, "Active", 0);
    public event Action<SuspensionState>? StateChanged;

    public SuspensionMonitor(
        Func<PerformanceSettings> getPerfSettings,
        MonitorManager monitorManager,
        CrashLogger logger)
    {
        _getPerfSettings = getPerfSettings;
        _monitorManager = monitorManager;
        _logger = logger;

        CreateHandle(new CreateParams());

        _wtsRegistered = NativeMethods.WTSRegisterSessionNotification(Handle, NativeMethods.NOTIFY_FOR_THIS_SESSION);

        var g1 = NativeMethods.GUID_CONSOLE_DISPLAY_STATE;
        _displayPowerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(Handle, ref g1, 0);

        var g2 = NativeMethods.GUID_MONITOR_POWER_ON;
        _monitorPowerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(Handle, ref g2, 0);

        _occlusionTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _occlusionTimer.Tick += (_, _) => EvaluateWindowOcclusion();
        _occlusionTimer.Start();
    }

    public void RegisterOwnWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            _ignoredOwnHandles.Add(hwnd);
        }
    }

    public void ReevaluateNow() => EvaluateWindowOcclusion();

    private void EvaluateWindowOcclusion()
    {
        var perf = _getPerfSettings();
        if (!perf.PauseOnFullscreen && !perf.PauseOnMaximizedWindow)
        {
            SetOcclusion(false, string.Empty);
            return;
        }

        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || _ignoredOwnHandles.Contains(fg) || !NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
        {
            SetOcclusion(false, string.Empty);
            return;
        }

        var cls = NativeMethods.GetClassNameSafe(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "Windows.UI.Core.CoreWindow" or "ApplicationFrameWindow")
        {
            SetOcclusion(false, string.Empty);
            return;
        }

        if (!NativeMethods.GetWindowRect(fg, out var rect))
        {
            SetOcclusion(false, string.Empty);
            return;
        }

        var primary = _monitorManager.GetPrimaryDisplay();
        var winRect = new Rectangle(rect.Left, rect.Top, rect.Width, rect.Height);
        bool isZoomed = NativeMethods.IsZoomed(fg);

        if (isZoomed)
        {
            bool coversWork = winRect.Left <= primary.WorkingArea.Left + 8 &&
                              winRect.Top <= primary.WorkingArea.Top + 8 &&
                              winRect.Right >= primary.WorkingArea.Right - 8 &&
                              winRect.Bottom >= primary.WorkingArea.Bottom - 8;

            if (perf.PauseOnMaximizedWindow && coversWork)
            {
                SetOcclusion(true, $"Maximized window ({cls})");
                return;
            }
        }
        else
        {
            bool coversFull = winRect.Left <= primary.Bounds.Left + 2 &&
                              winRect.Top <= primary.Bounds.Top + 2 &&
                              winRect.Right >= primary.Bounds.Right - 2 &&
                              winRect.Bottom >= primary.Bounds.Bottom - 2;

            if (perf.PauseOnFullscreen && coversFull)
            {
                SetOcclusion(true, $"Fullscreen window ({cls})");
                return;
            }
        }

        SetOcclusion(false, string.Empty);
    }

    private void SetOcclusion(bool occluded, string reason)
    {
        if (_occludedByWindow == occluded && _occlusionReason == reason) return;
        _occludedByWindow = occluded;
        _occlusionReason = reason;
        RecomputeState();
    }

    private void RecomputeState()
    {
        var perf = _getPerfSettings();
        bool nextSuspended = false;
        string reason = "Active";

        if (_systemSleeping && perf.PauseOnSleep)
        {
            nextSuspended = true;
            reason = "System Sleep";
        }
        else if (_sessionLocked && perf.PauseOnSessionLock)
        {
            nextSuspended = true;
            reason = "Session Locked";
        }
        else if (_displayOff && perf.PauseOnDisplayOff)
        {
            nextSuspended = true;
            reason = "Display Off";
        }
        else if (_occludedByWindow)
        {
            nextSuspended = true;
            reason = _occlusionReason;
        }

        if (CurrentState.IsSuspended == nextSuspended && CurrentState.Reason == reason)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        double resumeMs = CurrentState.LastResumeMs;
        if (CurrentState.IsSuspended && !nextSuspended)
        {
            sw.Stop();
            resumeMs = sw.Elapsed.TotalMilliseconds;
        }

        CurrentState = new SuspensionState(nextSuspended, reason, resumeMs);
        _logger.Info($"Suspension state -> suspended={nextSuspended} ({reason})");
        StateChanged?.Invoke(CurrentState);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_WTSSESSION_CHANGE)
        {
            int evt = m.WParam.ToInt32();
            if (evt == NativeMethods.WTS_SESSION_LOCK)
            {
                _sessionLocked = true;
                RecomputeState();
            }
            else if (evt == NativeMethods.WTS_SESSION_UNLOCK)
            {
                _sessionLocked = false;
                RecomputeState();
            }
        }
        else if (m.Msg == NativeMethods.WM_POWERBROADCAST)
        {
            int pbt = m.WParam.ToInt32();
            if (pbt == NativeMethods.PBT_APMSUSPEND)
            {
                _systemSleeping = true;
                RecomputeState();
            }
            else if (pbt == NativeMethods.PBT_APMRESUMEAUTOMATIC || pbt == NativeMethods.PBT_APMRESUMESUSPEND)
            {
                _systemSleeping = false;
                RecomputeState();
            }
            else if (pbt == NativeMethods.PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                var pbs = Marshal.PtrToStructure<NativeMethods.POWERBROADCAST_SETTING>(m.LParam);
                if (pbs.PowerSetting == NativeMethods.GUID_CONSOLE_DISPLAY_STATE ||
                    pbs.PowerSetting == NativeMethods.GUID_MONITOR_POWER_ON)
                {
                    // 0 = Off, 1 = On, 2 = Dimmed
                    _displayOff = pbs.Data == 0;
                    RecomputeState();
                }
            }
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        _occlusionTimer.Stop();
        _occlusionTimer.Dispose();

        if (_wtsRegistered && Handle != IntPtr.Zero)
        {
            NativeMethods.WTSUnRegisterSessionNotification(Handle);
            _wtsRegistered = false;
        }
        if (_displayPowerNotifyHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_displayPowerNotifyHandle);
            _displayPowerNotifyHandle = IntPtr.Zero;
        }
        if (_monitorPowerNotifyHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_monitorPowerNotifyHandle);
            _monitorPowerNotifyHandle = IntPtr.Zero;
        }
        DestroyHandle();
    }
}
