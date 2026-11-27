# KAROS Architecture

**KAROS** (Kartik + OS) is a native Windows desktop wallpaper environment built on `.NET 10` (C# + Win32 P/Invoke), `WebView2`, `TypeScript`, and local `SQLite`/`JSON` persistence.

## 1. Design Goals & Constraints

- **True Desktop Integration**: Renders behind Windows desktop icons (`SHELLDLL_DefView` / `SysListView32`), preserving normal Explorer icon clicking, double-clicking, selection, dragging, and context menus.
- **Retro Computing Aesthetic**: Classic DOS / old Windows CMD / Windows 7 & XP beveled rectangular borders, square corners (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND` on Windows 11), monospaced typography, zero glassmorphism, zero rounded cards, and zero remote assets.
- **Single-WebView2 Footprint**: Only one `WebView2` instance is used for the wallpaper canvas and three widgets (`Clock`, `Calendar`, `To-do`). The Command Terminal and Settings windows use lightweight native Win32/WinForms windows to minimize RAM and open latency.
- **Offline & Local-First**: Zero internet requests, zero cloud sync, zero external scripts or fonts. All data lives under `%LOCALAPPDATA%\KAROS\`.
- **Safe & Explicit Command Execution**: Commands are parsed by an explicit registry in `KAROS.Core`; arbitrary shell/PowerShell forwarding is strictly forbidden.

---

## 2. Process & Module Layout

```text
KAROS/
├── KAROS.sln
├── src/
│   ├── KAROS.Core/       # Domain models, command parser/registry, smart path resolver, SQLite & JSON stores, color contrast
│   ├── KAROS.Host/       # Win32 desktop attachment, input routing, hotkeys, taskbar auto-hide, power/suspension, WebView2 host, Terminal, Settings
│   └── KAROS.Renderer/   # Pure TypeScript + HTML + CSS (Clock, Calendar, To-do)
├── tests/
│   ├── KAROS.Core.Tests/
│   └── KAROS.IntegrationTests/
├── scripts/
└── docs/
```

---

## 3. Windows Desktop Integration Architecture

### 3.1 Desktop Layer Attachment (`IDesktopHostBackend`)

`WindowsDesktopBackend` isolates all Win32 desktop parenting from the renderer and supports multiple Windows desktop composition topologies:

1. **Locate `Progman` (`Program Manager`)** and send `SendMessageTimeout(progman, 0x052C, 0xD, 0x1, SMTO_NORMAL, 1000)` (with `(0, 0)` fallback) to ensure the desktop wallpaper worker layer exists.
2. **Detect Composition Topology**:
   - **Pre-24H2 / Classic WorkerW**: Top-level `WorkerW` containing `SHELLDLL_DefView`, followed in Z-order by an empty sibling top-level `WorkerW`. Our wallpaper host window attaches via `SetParent(wallpaperHwnd, targetWorkerW)`.
   - **Windows 11 24H2+ / 26H2 Raised Desktop**: `Progman` carries `WS_EX_NOREDIRECTIONBITMAP`, `SHELLDLL_DefView` remains a child of `Progman`, and `0x052C` creates/positions a `WorkerW` child inside `Progman`. Our wallpaper host applies `WS_EX_LAYERED` (`alpha = 255`), attaches to `Progman`, sits immediately behind `SHELLDLL_DefView` via `SetWindowPos`, and pushes any child `WorkerW` layers below `wallpaperHwnd`.
   - **Single-Layer Fallback**: If `SHELLDLL_DefView` is directly under `Progman` with no `WorkerW` created, attach to `Progman` immediately behind `SHELLDLL_DefView`.
3. **Failure Handling**: If no valid desktop shell parent (`Progman` / `SHELLDLL_DefView`) can be attached, KAROS emits a detailed diagnostic and stops rather than silently running as a normal floating window (unless explicitly launched with `--safe` for safe-mode diagnostics).
4. **Explorer Recovery**: Registers `RegisterWindowMessage("TaskbarCreated")` and periodically verifies `IsWindow(attachedParent)` / `IsWindow(shellDefView)` on shell events to reattach automatically if `explorer.exe` restarts.

### 3.2 Click-Through Wallpaper & Interactive Widgets

- **Wallpaper Window (`WallpaperForm`)**: Lives behind desktop icons with `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`. Desktop icons, rubber-band selection, context menus, and icon double-clicks go directly to `SysListView32`.
- **Interactive Widget Input Overlay (`WidgetInputOverlay`)**: A separate transparent layered hit-testing window (`alpha = 1`, `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, kept just above the desktop and below all application windows). Using `SetWindowRgn`, its hit-test region covers **only** interactive widget bounds (`Calendar` and `To-do` panels — `Clock` remains 100% click-through). Mouse clicks and wheel events inside those regions are routed to the renderer via strict IPC; clicks anywhere else pass straight through to Windows Explorer.
- **Inline Text Entry**: Clicking `+` or editing a task displays a borderless classic Win32 `TextBox` aligned over the To-do entry row so typing, IME, and Enter/Esc work natively without transferring focus to `Progman`.
- **Empty-Desktop Double-Click (`DesktopDoubleClickDetector`)**: Uses a lightweight `WH_MOUSE_LL` listener that returns immediately unless `WM_LBUTTONDOWN` occurs over `SysListView32` within `GetDoubleClickTime()`. On a double-click, it dispatches off the hook thread (`BeginInvoke`) so `AccessibleObjectFromPoint` (`oleacc.dll`) safely verifies `childId == 0` (`ROLE_SYSTEM_LIST` empty space, never a `ROLE_SYSTEM_LISTITEM` icon) before toggling/opening the Terminal.

---

## 4. Renderer & IPC Security

- `WallpaperForm` initializes a single `CoreWebView2Environment` stored under `%LOCALAPPDATA%\KAROS\webview\`.
- Assets load from mapped local virtual hosts (`https://karos.local/` for `dist/` and `https://karos-assets.local/` for `%LOCALAPPDATA%\KAROS\assets\wallpapers\`).
- `NavigationStarting` blocks all non-local URLs; `NewWindowRequested` is canceled; DevTools and default browser context menus are disabled in release mode.
- WebView2 -> Host messages are strictly JSON-deserialized and validated against an allowlisted action table (`IpcValidator`). No arbitrary method invocation or shell forwarding exists.

---

## 5. Native Terminal, Settings & Blur

- **Terminal (`TerminalForm`)**: Native classic Win32-styled window (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND`) with a custom classic grey Windows 7 title bar displaying the host name (default `karos`), square min/max/close buttons, hidden output scrollbar with mouse-wheel scrolling, configurable `{user}@{host}:$ ` prompt, Tab autocomplete, inline command suggestions, Up/Down history, and app alias launching (`shell:AppsFolder` / Start Menu / `App Paths`).
- **Background Blur**: Opening `TerminalForm` signals the wallpaper renderer (`SyncBlurState` + `syncState.blurActive`) to apply CSS backdrop blur (`filter: blur(6px)`) strictly to KAROS's own wallpaper/widget container behind the desktop icons. Desktop icons, the Terminal itself, and other Windows applications remain crisp and unblurred; closing, minimizing, or resuming from suspension explicitly re-syncs the active blur state so blur never sticks without an open terminal.
- **Settings (`SettingsForm`)**: Separate native retro-styled settings dialog with 7 sections (`General`, `Desktop`, `Widgets`, `Terminal`, `App Aliases`, `Performance`, `Windows Integration`) applying changes live, plus a `Quit KAROS` action.

---

## 6. Persistence & Local Storage (`%LOCALAPPDATA%\KAROS`)

- `config\settings.json` (+ `.bak` atomic swap) — appearance, colors, image fit, widget bounds, terminal prompt/bounds/history, app aliases, performance, and startup preferences.
- `config\taskbar_state.json` — snapshot of original Windows taskbar auto-hide state for clean shutdown and crash-recovery restoration.
- `data\karos.db` — SQLite (`Microsoft.Data.Sqlite`) tables `tasks` (active) and `task_logs` (completed tasks with UTC & local completion timestamps).
- `assets\wallpapers\` — imported background images copied locally so temporary files never break wallpaper loading.
- `logs\` — rotating diagnostic and crash logs.
- `webview\` — isolated WebView2 user data directory.

---

## 7. Performance & Suspension Lifecycle

- **Idle Rendering**: Clock aligns a timer to minute boundaries (seconds never rendered); the static wallpaper and widgets run zero continuous `requestAnimationFrame` loops.
- **Automatic Suspension (`SuspensionMonitor`)**: Suspends renderer animation loops and throttles WebView2 via `CoreWebView2.IsSuspended` (where available and safe) when:
  - A fullscreen app covers the target monitor.
  - A maximized app occludes the desktop on the target monitor.
  - The Windows session is locked (`WTSRegisterSessionNotification`).
  - The display turns off or system enters sleep/hibernation (`WM_POWERBROADCAST`).
- **Taskbar Auto-Hide (`TaskbarAutoHideController`)**: Uses documented `SHAppBarMessage` (`ABM_GETSTATE` / `ABM_SETSTATE` with `ABS_AUTOHIDE`) without killing Explorer or touching undocumented registry keys.
