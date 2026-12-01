# KAROS Command Reference

All commands in the KAROS terminal are **case-insensitive** and dispatched through an explicit command registry (`KAROS.Core.Commands.BuiltInCommands`). KAROS never forwards arbitrary input to `cmd.exe` or PowerShell.

Press `Tab` for autocomplete (commands, subcommands, and paths) and `Up`/`Down` for persistent command history.

## Core Commands

| Command | Aliases | Description |
| --- | --- | --- |
| `help [cmd]` | `?` | List commands cleanly. |
| `clear` | `cls` | Clear terminal output. |
| `exit` | — | Close the terminal window while keeping the wallpaper running. |
| `quit` | `stop` | Quit KAROS completely and restore taskbar state. |
| `settings` | — | Open the KAROS Settings window. |
| `widgets` | `widget` | View or toggle desktop widgets (`widgets [status\|on\|off\|toggle\|clock\|calendar\|todo]`). |
| `prompt` | `config` | View or customize prompt user/host names (`prompt user <name>`, `prompt host <name>`, `prompt reset`). |
| `alias` | — | Manage app aliases (`alias add <key> <app>`, `alias del <key>`, `alias reset`). |
| `apps` | — | List discovered installed Windows apps (`apps [filter]`). |

## System & Power

| Command | Aliases | Description |
| --- | --- | --- |
| `lock` | — | Lock the Windows workstation immediately. |
| `sleep` | `suspend` | Put Windows to sleep immediately. |
| `hibernate` | — | Hibernate the PC (if hibernation is enabled in Windows). |
| `shutdown [seconds\|now\|cancel]` | `poweroff` | Shut down Windows immediately, after `seconds`, or `cancel` a scheduled shutdown. |
| `restart [seconds\|now\|cancel]` | `reboot` | Restart Windows immediately, after `seconds`, or `cancel` a scheduled restart. |
| `signout` | `logoff`, `logout` | Sign out of the current Windows session and restore taskbar state. |

## Filesystem & Navigation

| Command | Aliases | Description |
| --- | --- | --- |
| `pwd` | — | Print current working directory. |
| `ls [path]` | `dir` | List directories and files cleanly. |
| `cd <path\|segments>` | — | Resolve directory path, update working directory, and open it in Windows File Explorer. |
| `open <path>` | — | Open a local file or folder via Windows Shell. |
| `mkdir <name\|path>` | `md` | Create a directory. |

### Smart Path Resolution (`cd`)

- Space-separated shorthand: `cd d kartik movies` resolves to `D:\Kartik\Movies`.
- Quoted paths with spaces: `cd "D:\Kartik\My Projects"`.
- Conventional paths: `cd D:\Kartik\Movies`, `cd ..`, `cd .`, `cd \`.
- Performs explicit case-insensitive segment enumeration (`StringComparison.OrdinalIgnoreCase`) and reports missing drives, missing segments, or ambiguous case-sensitive matches without guessing silently.

## Applications & Widgets

| Command | Aliases | Description |
| --- | --- | --- |
| `cal` / `calc` | — | Launch the Windows Calculator (`calc.exe`). Never opens the KAROS calendar. |
| `todo` | — | List active tasks (`todo` or `todo list`). |
| `todo add <text>` | — | Add a task to SQLite storage and update the To-do widget immediately. |
| `todo done <id>` | — | Complete task `#id`, move it to `task_logs` with timestamp, and remove from active list. |
| `todo edit <id> <text>` | — | Update active task text. |
| `todo del <id>` | — | Permanently delete an active task. |
| `logs [limit]` | — | View completed task history with local timestamps. |

## Appearance

| Command | Description |
| --- | --- |
| `color` | Show current independent color roles. |
| `color <0A>` | Apply a classic 2-character CMD hex background/foreground pair to the terminal. |
| `color desktop-bg <#RRGGBB>` | Set desktop background color (`solid` mode). |
| `color desktop-fg <#RRGGBB\|auto>` | Set desktop foreground color or automatic WCAG luminance contrast. |
| `color panel-bg <#RRGGBB>` | Set widget panel background color. |
| `color panel-fg <#RRGGBB\|auto>` | Set widget text color or `auto`. |
| `color terminal-bg <#RRGGBB>` | Set terminal body background. |
| `color terminal-fg <#RRGGBB\|auto>` | Set terminal text color or `auto`. |
| `color border <#RRGGBB>` | Set widget edge border tint. |
| `color accent <#RRGGBB>` | Set today's date highlight color on the calendar. |
| `color reset` | Reset all color roles to defaults (`#0000AA` DOS blue, black terminal, etc.). |
| `background status` | Show current background mode, color, image, and fit. |
| `background solid <#RRGGBB>` | Switch to solid background color. |
| `background image "<path>"` | Import a local image into `%LOCALAPPDATA%\KAROS\assets\wallpapers` and apply it. |
| `background fit <mode>` | Set image fit: `cover`, `contain`, `stretch`, `center`, or `tile`. |
