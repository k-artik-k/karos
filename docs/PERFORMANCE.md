# KAROS Performance & Resource Measurements

## Test Environment

Measured directly on the compiled self-contained `win-x64` Release binary (`publish\win-x64\KAROS.exe --benchmark`) using an isolated temporary data directory:

- **OS**: Windows 11 Home Single Language `26H2` (Build `26300.10075`, x64)
- **.NET**: `.NET 10.0.15` (Self-Contained `win-x64`)
- **WebView2 Runtime**: Microsoft Edge WebView2 `158.0.4370.33`
- **CPU Logical Cores**: `12`
- **Sampling Method**: 3-second steady-state measurement window per phase summing WorkingSet64 and TotalProcessorTime delta across `KAROS.exe` and its child `msedgewebview2.exe` process tree (`6` Chromium helper processes). Note: `--benchmark` runs in `safeMode` preview window (`1024x680`) inside an isolated session without Explorer `Progman`.

## Measured Results

| Phase | Host RAM (MB) | WebView2 RAM (MB) | Total RAM (MB) | CPU Usage (% of 12 cores) |
| --- | ---: | ---: | ---: | ---: |
| **Idle (Static)** | 81.1 | 321.6 | **402.8** | **1.13%** |
| **Suspended** | 81.0 | 321.6 | **402.6** | **0.09%** |

- **Resume Latency (host + `CoreWebView2.Resume()` trigger)**: **2.05 ms**

## Architecture Notes on Resource Efficiency

1. **Zero Polling Clock & Calendar**:
   - `ClockWidget` computes exact milliseconds until the next minute boundary (`seconds == 0`) via `setTimeout` and renders hours and minutes only.
   - `CalendarWidget` schedules a single timer to local midnight (`00:00:01`).
2. **True Suspension (`SuspensionMonitor` + `CoreWebView2.TrySuspendAsync`)**:
   - Pauses JS timers immediately on fullscreen window occlusion, maximized window occlusion, session lock (`WTS_SESSION_LOCK`), monitor power off (`GUID_CONSOLE_DISPLAY_STATE`), and system sleep (`PBT_APMSUSPEND`), and deep-suspends WebView2 (`TrySuspendAsync`) cleanly after delay/lock.
   - Dropped measured total CPU usage to **0.09%** during suspension.
3. **Native Terminal & Settings Windows**:
   - `TerminalForm` and `SettingsForm` are pure Win32/WinForms windows, avoiding a second WebView2 instance and launching immediately on `Ctrl+Space` or empty-desktop double-click.
