using System.Runtime.InteropServices;
using KAROS.Host.Diagnostics;
using KAROS.Host.Win32;

namespace KAROS.Host.Input;

/// <summary>
/// Detects double-clicks strictly on empty Windows desktop space (SysListView32 with CHILDID_SELF),
/// offloading accessibility hit-testing off the WH_MOUSE_LL hook callback onto the UI thread.
/// </summary>
public sealed class DesktopDoubleClickDetector : IDisposable
{
    private readonly Control _uiDispatcher;
    private readonly Func<IReadOnlyList<Rectangle>> _getWidgetInteractiveRects;
    private readonly Func<bool> _isEnabled;
    private readonly Action _onEmptyDesktopDoubleClick;
    private readonly CrashLogger _logger;

    private NativeMethods.LowLevelMouseProc? _procDelegate;
    private IntPtr _hookHandle;
    private uint _lastClickTick;
    private NativeMethods.POINT _lastClickPoint;

    public DesktopDoubleClickDetector(
        Control uiDispatcher,
        Func<IReadOnlyList<Rectangle>> getWidgetInteractiveRects,
        Func<bool> isEnabled,
        Action onEmptyDesktopDoubleClick,
        CrashLogger logger)
    {
        _uiDispatcher = uiDispatcher;
        _getWidgetInteractiveRects = getWidgetInteractiveRects;
        _isEnabled = isEnabled;
        _onEmptyDesktopDoubleClick = onEmptyDesktopDoubleClick;
        _logger = logger;
    }

    public void Start()
    {
        if (_hookHandle != IntPtr.Zero) return;

        _procDelegate = HookCallback;
        IntPtr hMod = NativeMethods.GetModuleHandle(null);
        _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _procDelegate, hMod, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            _logger.Warn($"Failed to install desktop double-click detector hook (Win32 {Marshal.GetLastWin32Error()}).");
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && wParam.ToInt32() == NativeMethods.WM_LBUTTONDOWN && _isEnabled())
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                HandleLeftButtonDownFast(info.pt, info.time);
            }
        }
        catch
        {
            // Never disrupt mouse input delivery
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void HandleLeftButtonDownFast(NativeMethods.POINT pt, uint tick)
    {
        foreach (var rect in _getWidgetInteractiveRects())
        {
            if (rect.Contains(pt.X, pt.Y))
            {
                _lastClickTick = 0;
                return;
            }
        }

        var hwnd = NativeMethods.WindowFromPoint(pt);
        if (!IsDesktopListView(hwnd))
        {
            _lastClickTick = 0;
            return;
        }

        uint maxDelay = NativeMethods.GetDoubleClickTime();
        int maxDx = Math.Max(4, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDOUBLECLK));
        int maxDy = Math.Max(4, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDOUBLECLK));

        bool withinTime = _lastClickTick != 0 && unchecked(tick - _lastClickTick) <= maxDelay;
        bool withinDist = Math.Abs(pt.X - _lastClickPoint.X) <= maxDx && Math.Abs(pt.Y - _lastClickPoint.Y) <= maxDy;

        if (!withinTime || !withinDist)
        {
            _lastClickTick = tick;
            _lastClickPoint = pt;
            return;
        }

        _lastClickTick = 0;

        // Offload AccessibleObjectFromPoint COM call to UI thread so hook returns instantaneously
        if (!_uiDispatcher.IsDisposed && _uiDispatcher.IsHandleCreated)
        {
            _uiDispatcher.BeginInvoke(() =>
            {
                if (IsEmptyDesktopPoint(pt))
                {
                    _onEmptyDesktopDoubleClick();
                }
            });
        }
    }

    private static bool IsDesktopListView(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var cls = NativeMethods.GetClassNameSafe(hwnd);
        if (!string.Equals(cls, "SysListView32", StringComparison.Ordinal)) return false;

        var parent = NativeMethods.GetParent(hwnd);
        return string.Equals(NativeMethods.GetClassNameSafe(parent), "SHELLDLL_DefView", StringComparison.Ordinal);
    }

    private static bool IsEmptyDesktopPoint(NativeMethods.POINT pt)
    {
        try
        {
            int hr = NativeMethods.AccessibleObjectFromPoint(pt, out _, out var varChild);
            if (hr != 0) return false;
            return varChild is int childId && childId == 0;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
