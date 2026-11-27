# KAROS

**KAROS** (**Kar**tik + **OS**) is a native Windows desktop wallpaper environment (`C#` / `.NET 10` / `WebView2`) that renders behind desktop icons with retro Windows 7/XP square widgets and an interactive command terminal.

## Features

- **Desktop-Layered Wallpaper**: Attaches behind desktop icons (`Progman` / `SHELLDLL_DefView`) while keeping icons, dragging, and context menus normal.
- **Borderless Win7 Widgets**: Top-left digital **Clock**, **Calendar**, and SQLite-backed **To-do** list.
- **Command Terminal (`Ctrl+Space` or double-click empty desktop)**: Retro terminal (`kartik@karos:$`) with background blur, app aliases (`code`, `ps`, `brave`, `whatsapp`, etc.), `todo` management, `cd` shorthand, and customizable colors/wallpapers.
- **Native Settings & Recovery**: Preferences dialog (`settings`), taskbar auto-hide restoration (`--restore-taskbar`), and auto-suspension when windows cover the screen.

## Quick Shortcuts

| Action | Trigger |
| --- | --- |
| Open / hide terminal | `Ctrl+Space` or double-click empty desktop |
| Hide terminal | `exit` or `Esc` |
| Quit KAROS | `quit` / `stop`, tray menu, or Settings -> **Quit KAROS** |
| Restore taskbar | `KAROS.exe --restore-taskbar` |

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Commands](docs/COMMANDS.md)
- [Desktop Integration](docs/DESKTOP-INTEGRATION.md)
- [Performance](docs/PERFORMANCE.md)
