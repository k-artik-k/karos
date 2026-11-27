using System.Runtime.InteropServices;
using System.Text.Json;
using KAROS.Core.Settings;
using KAROS.Host.Diagnostics;
using KAROS.Host.Win32;

namespace KAROS.Host.Taskbar;

public sealed class TaskbarStateSnapshot
{
    public bool OriginalAutoHide { get; set; }
    public bool OriginalAlwaysOnTop { get; set; }
    public bool KarosModifiedTaskbar { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
}

/// <summary>
/// Manages Windows taskbar auto-hide cleanly using SHAppBarMessage (ABM_GETSTATE / ABM_SETSTATE),
/// preserving original state on disk for clean shutdown and unexpected crash recovery.
/// </summary>
public sealed class TaskbarAutoHideController
{
    private readonly AppPaths _paths;
    private readonly CrashLogger _logger;
    private bool _hasBaseline;
    private TaskbarStateSnapshot _snapshot = new();

    public bool IsCurrentlyAutoHide => (GetCurrentAppBarState() & NativeMethods.ABS_AUTOHIDE) != 0;

    public TaskbarAutoHideController(AppPaths paths, CrashLogger logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public void ApplyPreference(bool enableAutoHide)
    {
        try
        {
            EnsureSnapshotRecorded();

            if (enableAutoHide)
            {
                SetAutoHideState(autoHide: true, alwaysOnTop: _snapshot.OriginalAlwaysOnTop);
                _snapshot.KarosModifiedTaskbar = true;
                SaveSnapshot(_snapshot);
                _logger.Info($"Taskbar auto-hide enabled via SHAppBarMessage (originalAutoHide={_snapshot.OriginalAutoHide}).");
            }
            else
            {
                RestoreOriginalState();
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to update taskbar auto-hide state.", ex);
        }
    }

    public void RestoreOriginalState()
    {
        try
        {
            if (!_hasBaseline && TryLoadSnapshot(out var diskSnapshot))
            {
                _snapshot = diskSnapshot;
                _hasBaseline = true;
            }

            if (!_hasBaseline)
            {
                return;
            }

            if (_snapshot.KarosModifiedTaskbar)
            {
                SetAutoHideState(_snapshot.OriginalAutoHide, _snapshot.OriginalAlwaysOnTop);
                _logger.Info($"Restored original Windows taskbar state (autoHide={_snapshot.OriginalAutoHide}).");
            }

            ClearSnapshotFile();
            _hasBaseline = false;
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to restore Windows taskbar state.", ex);
        }
    }

    public bool RecoverFromCrashIfNeeded()
    {
        if (!TryLoadSnapshot(out var disk)) return false;
        if (!disk.KarosModifiedTaskbar) return false;

        _snapshot = disk;
        _hasBaseline = true;
        _logger.Warn($"Detected unrecovered taskbar state snapshot from {disk.RecordedUtc:O}; restoring original autoHide={disk.OriginalAutoHide}.");
        SetAutoHideState(disk.OriginalAutoHide, disk.OriginalAlwaysOnTop);
        ClearSnapshotFile();
        _hasBaseline = false;
        return true;
    }

    private void EnsureSnapshotRecorded()
    {
        if (_hasBaseline) return;

        // If an unrecovered snapshot exists from an unexpected termination, preserve its OriginalAutoHide!
        if (TryLoadSnapshot(out var existing) && existing.KarosModifiedTaskbar)
        {
            _snapshot = existing;
            _hasBaseline = true;
            return;
        }

        int current = GetCurrentAppBarState();
        _snapshot = new TaskbarStateSnapshot
        {
            OriginalAutoHide = (current & NativeMethods.ABS_AUTOHIDE) != 0,
            OriginalAlwaysOnTop = (current & NativeMethods.ABS_ALWAYSONTOP) != 0,
            KarosModifiedTaskbar = false,
            RecordedUtc = DateTimeOffset.UtcNow
        };
        SaveSnapshot(_snapshot);
        _hasBaseline = true;
    }

    private static int GetCurrentAppBarState()
    {
        var abd = new NativeMethods.APPBARDATA
        {
            cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>()
        };
        return unchecked((int)NativeMethods.SHAppBarMessage(NativeMethods.ABM_GETSTATE, ref abd).ToUInt64());
    }

    private static void SetAutoHideState(bool autoHide, bool alwaysOnTop)
    {
        var trayWnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        int flags = 0;
        if (autoHide) flags |= NativeMethods.ABS_AUTOHIDE;
        if (alwaysOnTop) flags |= NativeMethods.ABS_ALWAYSONTOP;

        var abd = new NativeMethods.APPBARDATA
        {
            cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
            hWnd = trayWnd,
            lParam = new IntPtr(flags)
        };
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETSTATE, ref abd);
    }

    private void SaveSnapshot(TaskbarStateSnapshot snapshot)
    {
        _paths.EnsureDirectoriesExist();
        File.WriteAllText(_paths.TaskbarStatePath, JsonSerializer.Serialize(snapshot));
    }

    private bool TryLoadSnapshot(out TaskbarStateSnapshot snapshot)
    {
        snapshot = new TaskbarStateSnapshot();
        if (!File.Exists(_paths.TaskbarStatePath)) return false;
        try
        {
            var parsed = JsonSerializer.Deserialize<TaskbarStateSnapshot>(File.ReadAllText(_paths.TaskbarStatePath));
            if (parsed is null) return false;
            snapshot = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ClearSnapshotFile()
    {
        try
        {
            if (File.Exists(_paths.TaskbarStatePath))
            {
                File.Delete(_paths.TaskbarStatePath);
            }
        }
        catch
        {
            // Ignore cleanup failure
        }
    }
}
