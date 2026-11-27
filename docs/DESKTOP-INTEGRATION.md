# Windows Desktop Integration

KAROS renders behind Windows desktop icons (`SHELLDLL_DefView` / `SysListView32`) without replacing `explorer.exe` or altering the user's static Windows wallpaper registry settings.

## 1. Desktop Window Hierarchy Topologies

`WindowsDesktopBackend` (`src/KAROS.Host/Desktop/WindowsDesktopBackend.cs`) implements `IDesktopHostBackend` and detects the live desktop composition dynamically:

1. **Send `0x052C` to `Progman`**:
   `SendMessageTimeout(progman, 0x052C, 0xD, 0x1, SMTO_NORMAL | SMTO_ABORTIFHUNG, 1000)` triggers Explorer to expose or initialize its desktop wallpaper host layer.
2. **Classic Top-Level `WorkerW` Topology (Windows 10 & Windows 11 pre-24H2)**:
   - One top-level `WorkerW` owns `SHELLDLL_DefView` (which hosts `SysListView32`).
   - The immediately following sibling top-level `WorkerW` serves as the wallpaper host.
   - KAROS converts its wallpaper host `HWND` to `WS_CHILD | WS_CLIPSIBLINGS`, sets `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`, and calls `SetParent(wallpaperHwnd, siblingWorkerW)`.
3. **Raised Desktop Topology (Windows 11 24H2 / 25H2 / 26H2)**:
   - `Progman` carries `WS_EX_NOREDIRECTIONBITMAP`, `SHELLDLL_DefView` stays a direct child of `Progman`, and `0x052C` creates a `WorkerW` child inside `Progman` beneath `SHELLDLL_DefView`.
   - KAROS attaches to `Progman` as `WS_CHILD` and calls `SetWindowPos(wallpaperHwnd, shellDefViewHwnd, ...)` so `wallpaperHwnd` is inserted immediately **below** `SHELLDLL_DefView` and **above** any background `WorkerW` child.
4. **Z-Order Verification & Failure Behavior**:
   - After parenting, KAROS walks `GetWindow(defViewHwnd, GW_HWNDNEXT)` (or top-level `WorkerW` chain) to confirm the wallpaper `HWND` is strictly behind desktop icons.
   - If no desktop shell hierarchy can be resolved, KAROS displays a diagnostic error and exits instead of silently running as a floating window. Use `KAROS.exe --safe` only for explicit safe-mode inspection.

## 2. Click-Through Wallpaper & Interactive Widgets

- **Desktop Icons & Empty Space**: The wallpaper `WebView2` window lives behind `SHELLDLL_DefView`. Icon clicks, double-clicks, rubber-band selection, dragging, and right-click context menus remain owned by Explorer.
- **Interactive Widget Input Overlay (`WidgetInputOverlay`)**:
  - A transparent (`LWA_ALPHA = 1`, `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`) layered overlay window positioned below normal application windows (`HWND_BOTTOM`, or above `Progman` when the desktop itself is foregrounded via `Win+D`).
  - Uses `SetWindowRgn` to restrict hit-testing **strictly** to the `Calendar` and `To-do` widget bounding rectangles reported by the renderer (the `Clock` widget remains click-through).
  - Forwards clicks and wheel events to the renderer over strict IPC; `+` and `Edit` launch a native borderless classic `TextBox` prompt with genuine keyboard focus.
- **Empty-Desktop Double-Click (`DesktopDoubleClickDetector`)**:
  - Monitors `WM_LBUTTONDOWN` via `WH_MOUSE_LL` (returning immediately on all other events).
  - Only when a double-click occurs directly on `SysListView32` (`SHELLDLL_DefView` child) outside widget rectangles, KAROS queries `oleacc.dll` (`AccessibleObjectFromPoint`).
  - Only `childId == 0` (`CHILDID_SELF`, empty desktop area) triggers the terminal; icon clicks (`childId > 0`) are ignored.

## 3. Explorer Restart & Display Recovery

- Listens for `TaskbarCreated` (`RegisterWindowMessage("TaskbarCreated")`) and verifies `IsAttachedHierarchyHealthy` every 3 seconds when active.
- Subscribes to `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, and `SystemEvents.DisplaySettingsChanged` to re-sync bounds and scaling on primary monitor changes.
- **V1 Display Scope**: V1 attaches to and renders on the **primary display**; `MonitorManager` enumerates all connected screens (`Screen.AllScreens`) so multi-monitor expansion can build on the same descriptor pipeline.

## 4. Taskbar Auto-Hide (`SHAppBarMessage`)

- Uses documented `SHAppBarMessage(ABM_GETSTATE)` / `SHAppBarMessage(ABM_SETSTATE)` with `ABS_AUTOHIDE`.
- Stores the pre-KAROS state in `%LOCALAPPDATA%\KAROS\config\taskbar_state.json`.
- Restores the original taskbar state on normal exit, unhandled crash handlers, or next-launch crash recovery (`KAROS.exe --restore-taskbar`).
- Never kills `explorer.exe` and never blocks `Win`, `Win+1..9`, `Win+B`, `Win+A`, `Win+N`, or `Win+D`.
