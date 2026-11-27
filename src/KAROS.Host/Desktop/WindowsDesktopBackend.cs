using KAROS.Core.Models;
using KAROS.Host.Win32;

namespace KAROS.Host.Desktop;

/// <summary>
/// Attaches KAROS behind Windows desktop icons across Windows 10, Windows 11 pre-24H2,
/// and Windows 11 24H2+/26H2 raised-desktop compositions.
/// </summary>
public sealed class WindowsDesktopBackend : IDesktopHostBackend
{
    private IntPtr _progmanHwnd;
    private IntPtr _defViewHwnd;
    private IntPtr _shellListViewHwnd;
    private IntPtr _targetParentHwnd;
    private IntPtr _insertAfterHwnd;
    private bool _isProgmanDirectHost;
    private int _explorerRestartCount;
    private string _lastTopology = "Uninitialized";

    public DesktopTopologyInfo InspectTopology()
    {
        var progman = NativeMethods.FindWindow("Progman", "Program Manager");
        if (progman == IntPtr.Zero)
        {
            progman = NativeMethods.FindWindow("Progman", null);
        }

        if (progman == IntPtr.Zero)
        {
            return new DesktopTopologyInfo(
                false,
                "MissingProgman",
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                "Progman ('Program Manager') window was not found. Windows Explorer desktop may not be running.");
        }

        // Trigger Explorer/Progman to initialize or expose the desktop WorkerW layer.
        NativeMethods.SendMessageTimeout(
            progman,
            0x052C,
            new UIntPtr(0xD),
            new IntPtr(0x1),
            NativeMethods.SMTO_NORMAL | NativeMethods.SMTO_ABORTIFHUNG,
            1000,
            out _);

        // 1. Classic Top-Level WorkerW Topology (Win10 / Win11 <24H2)
        IntPtr defView = IntPtr.Zero;
        IntPtr topLevelWorkerWithDefView = IntPtr.Zero;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            var cls = NativeMethods.GetClassNameSafe(hWnd);
            if (!string.Equals(cls, "WorkerW", StringComparison.Ordinal))
            {
                return true;
            }

            var dv = NativeMethods.FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero)
            {
                topLevelWorkerWithDefView = hWnd;
                defView = dv;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (topLevelWorkerWithDefView != IntPtr.Zero && defView != IntPtr.Zero)
        {
            var listView = FindShellListView(defView);
            var siblingWorkerW = NativeMethods.FindWindowEx(IntPtr.Zero, topLevelWorkerWithDefView, "WorkerW", null);
            if (siblingWorkerW != IntPtr.Zero)
            {
                return new DesktopTopologyInfo(
                    true,
                    "ClassicWorkerWSibling",
                    progman,
                    defView,
                    listView,
                    siblingWorkerW,
                    IntPtr.Zero,
                    false,
                    $"Attached topology ClassicWorkerWSibling: WorkerW=0x{siblingWorkerW.ToInt64():X} behind DefView=0x{defView.ToInt64():X}");
            }
        }

        // 2. Windows 11 24H2+ / 26H2 Raised Desktop Topology (SHELLDLL_DefView inside Progman)
        var progmanDefView = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (progmanDefView == IntPtr.Zero)
        {
            // Legacy (0, 0) fallback trigger
            NativeMethods.SendMessageTimeout(
                progman,
                0x052C,
                UIntPtr.Zero,
                IntPtr.Zero,
                NativeMethods.SMTO_NORMAL | NativeMethods.SMTO_ABORTIFHUNG,
                1000,
                out _);
            progmanDefView = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        }

        if (progmanDefView != IntPtr.Zero)
        {
            var listView = FindShellListView(progmanDefView);
            var childWorkerW = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            var progmanEx = unchecked((uint)NativeMethods.GetWindowLongPtr(progman, NativeMethods.GWL_EXSTYLE).ToInt64());
            bool hasNoRedirection = (progmanEx & NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0;

            string topoName = childWorkerW != IntPtr.Zero
                ? (hasNoRedirection ? "Win11RaisedDesktopProgmanChildWorkerW" : "ProgmanWithChildWorkerW")
                : "ProgmanDirectDefView";

            string childrenSummary = DescribeChildWindows(progman);

            return new DesktopTopologyInfo(
                true,
                topoName,
                progman,
                progmanDefView,
                listView,
                progman,
                progmanDefView,
                true,
                $"Attached topology {topoName}: Progman=0x{progman.ToInt64():X}, DefView=0x{progmanDefView.ToInt64():X}, ChildWorkerW=0x{childWorkerW.ToInt64():X}, NoRedir={hasNoRedirection}, Children=[{childrenSummary}]");
        }

        return new DesktopTopologyInfo(
            false,
            "UnresolvedDesktopHierarchy",
            progman,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            false,
            $"Progman (0x{progman.ToInt64():X}) found, but neither SHELLDLL_DefView nor wallpaper WorkerW could be resolved.");
    }

    public DesktopHostStatus Attach(IntPtr wallpaperHwnd, Rectangle screenBounds)
    {
        if (wallpaperHwnd == IntPtr.Zero || !NativeMethods.IsWindow(wallpaperHwnd))
        {
            return new DesktopHostStatus
            {
                IsAttached = false,
                DiagnosticMessage = "Wallpaper host HWND is invalid."
            };
        }

        var topo = InspectTopology();
        if (!topo.FoundDesktop || topo.TargetParentHwnd == IntPtr.Zero)
        {
            return new DesktopHostStatus
            {
                IsAttached = false,
                Topology = topo.TopologyName,
                ProgmanHandle = topo.ProgmanHwnd.ToInt64(),
                DiagnosticMessage = topo.Diagnostic
            };
        }

        // Convert to WS_CHILD and apply WS_EX_LAYERED (required on Win11 24H2+ when Progman has WS_EX_NOREDIRECTIONBITMAP
        // so DWM composites our window between SHELLDLL_DefView and the static WorkerW wallpaper layer).
        var style = unchecked((uint)NativeMethods.GetWindowLongPtr(wallpaperHwnd, NativeMethods.GWL_STYLE).ToInt64());
        style = (style & ~NativeMethods.WS_POPUP) | NativeMethods.WS_CHILD | NativeMethods.WS_CLIPSIBLINGS | NativeMethods.WS_CLIPCHILDREN;
        NativeMethods.SetWindowLongPtr(wallpaperHwnd, NativeMethods.GWL_STYLE, new IntPtr(unchecked((int)style)));

        var exStyle = unchecked((uint)NativeMethods.GetWindowLongPtr(wallpaperHwnd, NativeMethods.GWL_EXSTYLE).ToInt64());
        exStyle = (exStyle & ~NativeMethods.WS_EX_APPWINDOW)
                | NativeMethods.WS_EX_TOOLWINDOW
                | NativeMethods.WS_EX_NOACTIVATE
                | NativeMethods.WS_EX_TRANSPARENT
                | NativeMethods.WS_EX_LAYERED;
        NativeMethods.SetWindowLongPtr(wallpaperHwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(unchecked((int)exStyle)));

        NativeMethods.SetLayeredWindowAttributes(wallpaperHwnd, 0, 255, NativeMethods.LWA_ALPHA);
        NativeMethods.SetParent(wallpaperHwnd, topo.TargetParentHwnd);

        _progmanHwnd = topo.ProgmanHwnd;
        _defViewHwnd = topo.DefViewHwnd;
        _shellListViewHwnd = topo.ShellListViewHwnd;
        _targetParentHwnd = topo.TargetParentHwnd;
        _insertAfterHwnd = topo.InsertAfterHwnd;
        _isProgmanDirectHost = topo.IsProgmanDirectHost;
        _lastTopology = topo.TopologyName;

        bool zOk = EnsureZOrderAndBounds(wallpaperHwnd, screenBounds);
        bool verifiedBehind = VerifyStrictlyBehindIcons(wallpaperHwnd, topo);

        return new DesktopHostStatus
        {
            IsAttached = zOk && NativeMethods.GetParent(wallpaperHwnd) == topo.TargetParentHwnd,
            Topology = topo.TopologyName,
            ProgmanHandle = topo.ProgmanHwnd.ToInt64(),
            DefViewHandle = topo.DefViewHwnd.ToInt64(),
            ShellListViewHandle = topo.ShellListViewHwnd.ToInt64(),
            TargetParentHandle = topo.TargetParentHwnd.ToInt64(),
            WallpaperHandle = wallpaperHwnd.ToInt64(),
            ZOrderVerifiedBehindIcons = verifiedBehind,
            ExplorerRestartCount = _explorerRestartCount,
            LastAttachedUtc = DateTimeOffset.UtcNow,
            DiagnosticMessage = verifiedBehind
                ? topo.Diagnostic
                : $"{topo.Diagnostic} | Warning: Z-order verification behind SHELLDLL_DefView could not be confirmed."
        };
    }

    public bool EnsureZOrderAndBounds(IntPtr wallpaperHwnd, Rectangle screenBounds)
    {
        if (wallpaperHwnd == IntPtr.Zero || _targetParentHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_targetParentHwnd))
        {
            return false;
        }

        var origin = new NativeMethods.POINT { X = screenBounds.Left, Y = screenBounds.Top };
        NativeMethods.MapWindowPoints(IntPtr.Zero, _targetParentHwnd, ref origin, 1);

        var insertAfter = _insertAfterHwnd != IntPtr.Zero && NativeMethods.IsWindow(_insertAfterHwnd)
            ? _insertAfterHwnd
            : IntPtr.Zero;

        uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_NOOWNERZORDER;
        if (insertAfter == IntPtr.Zero)
        {
            flags |= NativeMethods.SWP_NOZORDER;
        }

        bool ok = NativeMethods.SetWindowPos(
            wallpaperHwnd,
            insertAfter,
            origin.X,
            origin.Y,
            screenBounds.Width,
            screenBounds.Height,
            flags);

        // On Win11 24H2+/26H2, explicitly sandwich our window ABOVE all WorkerW children inside Progman
        // (while staying directly below SHELLDLL_DefView).
        if (_isProgmanDirectHost && _progmanHwnd != IntPtr.Zero)
        {
            IntPtr childWorker = IntPtr.Zero;
            int guard = 0;
            while ((childWorker = NativeMethods.FindWindowEx(_progmanHwnd, childWorker, "WorkerW", null)) != IntPtr.Zero && guard++ < 16)
            {
                if (childWorker != wallpaperHwnd)
                {
                    NativeMethods.SetWindowPos(
                        childWorker,
                        wallpaperHwnd,
                        0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                }
            }
        }

        return ok;
    }

    public void Detach(IntPtr wallpaperHwnd)
    {
        if (wallpaperHwnd != IntPtr.Zero && NativeMethods.IsWindow(wallpaperHwnd))
        {
            NativeMethods.SetParent(wallpaperHwnd, IntPtr.Zero);
        }
        _targetParentHwnd = IntPtr.Zero;
        _defViewHwnd = IntPtr.Zero;
        _shellListViewHwnd = IntPtr.Zero;
    }

    public bool IsAttachedHierarchyHealthy(IntPtr wallpaperHwnd)
    {
        if (wallpaperHwnd == IntPtr.Zero || !NativeMethods.IsWindow(wallpaperHwnd)) return false;
        if (_targetParentHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_targetParentHwnd)) return false;
        if (_defViewHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_defViewHwnd)) return false;
        if (NativeMethods.GetParent(wallpaperHwnd) != _targetParentHwnd) return false;

        if (_isProgmanDirectHost)
        {
            // Verify wallpaperHwnd is still positioned below SHELLDLL_DefView and above WorkerW children
            IntPtr cur = NativeMethods.GetWindow(_defViewHwnd, NativeMethods.GW_HWNDNEXT);
            int guard = 0;
            while (cur != IntPtr.Zero && guard++ < 64)
            {
                if (cur == wallpaperHwnd) return true;
                if (string.Equals(NativeMethods.GetClassNameSafe(cur), "WorkerW", StringComparison.Ordinal))
                {
                    // A WorkerW child jumped ahead of our wallpaper window; trigger re-sandwich
                    return false;
                }
                cur = NativeMethods.GetWindow(cur, NativeMethods.GW_HWNDNEXT);
            }
            return false;
        }

        return true;
    }

    public void NotifyExplorerRestarted()
    {
        _explorerRestartCount++;
    }

    public string CurrentTopology => _lastTopology;

    private static IntPtr FindShellListView(IntPtr defView)
    {
        var lv = NativeMethods.FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
        return lv != IntPtr.Zero ? lv : NativeMethods.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    private static string DescribeChildWindows(IntPtr parent)
    {
        var list = new List<string>();
        NativeMethods.EnumChildWindows(parent, (ch, _) =>
        {
            if (NativeMethods.GetParent(ch) == parent)
            {
                NativeMethods.GetWindowRect(ch, out var r);
                list.Add($"{NativeMethods.GetClassNameSafe(ch)}(0x{ch.ToInt64():X},vis={NativeMethods.IsWindowVisible(ch)},{r.Width}x{r.Height})");
            }
            return list.Count < 10;
        }, IntPtr.Zero);
        return string.Join("; ", list);
    }

    private static bool VerifyStrictlyBehindIcons(IntPtr wallpaperHwnd, DesktopTopologyInfo topo)
    {
        if (topo.IsProgmanDirectHost)
        {
            IntPtr cur = NativeMethods.GetWindow(topo.DefViewHwnd, NativeMethods.GW_HWNDNEXT);
            int guard = 0;
            while (cur != IntPtr.Zero && guard++ < 64)
            {
                if (cur == wallpaperHwnd)
                {
                    return true;
                }
                cur = NativeMethods.GetWindow(cur, NativeMethods.GW_HWNDNEXT);
            }
            return false;
        }

        IntPtr defViewParent = NativeMethods.GetParent(topo.DefViewHwnd);
        if (defViewParent == IntPtr.Zero) return false;
        IntPtr walk = NativeMethods.GetWindow(defViewParent, NativeMethods.GW_HWNDNEXT);
        int topGuard = 0;
        while (walk != IntPtr.Zero && topGuard++ < 128)
        {
            if (walk == topo.TargetParentHwnd)
            {
                return NativeMethods.GetParent(wallpaperHwnd) == topo.TargetParentHwnd;
            }
            walk = NativeMethods.GetWindow(walk, NativeMethods.GW_HWNDNEXT);
        }
        return false;
    }
}
