using System.Globalization;
using KAROS.Core.Filesystem;
using KAROS.Core.Models;
using KAROS.Core.Services;

namespace KAROS.Core.Commands;

public static class BuiltInCommands
{
    private static readonly string[] ColorTargets =
    [
        "desktop-bg", "desktop-fg", "terminal-bg", "terminal-fg",
        "panel-bg", "panel-fg", "border", "accent", "reset"
    ];

    private static readonly string[] BackgroundSubcommands = ["status", "solid", "image", "fit"];
    private static readonly string[] FitModes = ["cover", "contain", "stretch", "center", "tile"];
    private static readonly string[] PowerSubcommands = ["now", "cancel"];
    private static readonly string[] WidgetSubcommands = ["status", "on", "off", "toggle", "clock", "calendar", "todo"];
    private static readonly string[] ToggleModes = ["on", "off", "toggle"];

    public static CommandRegistry CreateDefaultRegistry()
    {
        var reg = new CommandRegistry();

        reg.Register(new CommandDefinition(
            "help",
            ["?"],
            "command help",
            "help [cmd]",
            (cmd, _) => HandleHelp(cmd, reg),
            (args, _) =>
            {
                var p = args.Count > 0 ? args[^1] : string.Empty;
                return reg.GetAllCommands()
                    .Select(c => c.Name)
                    .Where(n => n.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }));

        reg.Register(new CommandDefinition(
            "clear",
            ["cls"],
            "clear terminal",
            "clear",
            (_, _) => new CommandExecutionResult([], ClearTerminal: true)));

        reg.Register(new CommandDefinition(
            "exit",
            [],
            "hide terminal",
            "exit",
            (_, _) => new CommandExecutionResult([], CloseTerminal: true)));

        reg.Register(new CommandDefinition(
            "quit",
            ["stop"],
            "quit karos",
            "quit",
            (_, _) => new CommandExecutionResult([], QuitApplication: true)));

        reg.Register(new CommandDefinition(
            "pwd",
            [],
            "current dir",
            "pwd",
            (_, env) => new CommandExecutionResult([new CommandOutputLine(env.CurrentDirectory, CommandOutputSeverity.Info)])));

        reg.Register(new CommandDefinition(
            "ls",
            ["dir"],
            "list files",
            "ls [path]",
            HandleListDirectory,
            CompletePathArg));

        reg.Register(new CommandDefinition(
            "cd",
            [],
            "open dir",
            "cd <path|parts>",
            HandleChangeDirectory,
            CompleteDirectoryArg));

        reg.Register(new CommandDefinition(
            "open",
            [],
            "open file/app",
            "open <path|app>",
            HandleOpenPathOrApp,
            CompleteOpenArg));

        reg.Register(new CommandDefinition(
            "mkdir",
            ["md"],
            "new folder",
            "mkdir <name>",
            HandleMakeDirectory));

        reg.Register(new CommandDefinition(
            "cal",
            ["calc"],
            "calculator",
            "cal | calc",
            (_, env) =>
            {
                env.Shell.OpenCalculator();
                return new CommandExecutionResult([new CommandOutputLine("calculator opened", CommandOutputSeverity.Success)]);
            }));

        reg.Register(new CommandDefinition(
            "todo",
            [],
            "tasks",
            "todo [list|add|done|edit|del]",
            HandleTodo,
            (args, _) =>
            {
                if (args.Count <= 1)
                {
                    var p = args.FirstOrDefault() ?? string.Empty;
                    return new[] { "list", "add", "done", "edit", "del" }
                        .Where(s => s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                }
                return [];
            }));

        reg.Register(new CommandDefinition(
            "logs",
            [],
            "done tasks",
            "logs [limit]",
            HandleLogs));

        reg.Register(new CommandDefinition(
            "color",
            [],
            "colors",
            "color <0A|role hex|reset>",
            HandleColor,
            (args, _) =>
            {
                if (args.Count <= 1)
                {
                    var p = args.FirstOrDefault() ?? string.Empty;
                    return ColorTargets.Where(t => t.StartsWith(p, StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                if (args.Count == 2 && args[0].EndsWith("-fg", StringComparison.OrdinalIgnoreCase))
                {
                    return ["auto"];
                }
                return [];
            }));

        reg.Register(new CommandDefinition(
            "background",
            ["bg"],
            "wallpaper",
            "bg [solid #hex|image path|fit mode]",
            HandleBackground,
            (args, _) =>
            {
                if (args.Count <= 1)
                {
                    var p = args.FirstOrDefault() ?? string.Empty;
                    return BackgroundSubcommands.Where(s => s.StartsWith(p, StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                if (args.Count == 2 && args[0].Equals("fit", StringComparison.OrdinalIgnoreCase))
                {
                    return FitModes.Where(f => f.StartsWith(args[1], StringComparison.OrdinalIgnoreCase)).Select(f => $"fit {f}").ToArray();
                }
                return [];
            }));

        reg.Register(new CommandDefinition(
            "alias",
            [],
            "app shortcuts",
            "alias [add <key> <app>|del <key>|reset]",
            HandleAlias,
            (args, env) =>
            {
                if (args.Count <= 1)
                {
                    var p = args.FirstOrDefault() ?? string.Empty;
                    return new[] { "add", "del", "reset" }
                        .Where(s => s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                }
                if (args.Count == 2 && args[0].Equals("del", StringComparison.OrdinalIgnoreCase))
                {
                    return env.Settings.AppAliases.Keys
                        .Where(k => k.StartsWith(args[1], StringComparison.OrdinalIgnoreCase))
                        .Select(k => $"del {k}")
                        .ToArray();
                }
                return [];
            }));

        reg.Register(new CommandDefinition(
            "apps",
            [],
            "installed apps",
            "apps [filter]",
            HandleApps));

        reg.Register(new CommandDefinition(
            "prompt",
            ["config"],
            "user@host",
            "prompt [user <name>|host <name>|reset]",
            HandlePrompt,
            (args, _) =>
            {
                if (args.Count <= 1)
                {
                    var p = args.FirstOrDefault() ?? string.Empty;
                    return new[] { "user", "host", "reset" }
                        .Where(s => s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                }
                return [];
            }));

        reg.Register(new CommandDefinition(
            "settings",
            [],
            "preferences",
            "settings",
            (_, _) => new CommandExecutionResult([], OpenSettings: true)));

        reg.Register(new CommandDefinition(
            "widgets",
            ["widget"],
            "toggle desktop widgets",
            "widgets [status|on|off|toggle|clock|calendar|todo]",
            HandleWidgets,
            (args, _) =>
            {
                if (args.Count <= 1)
                {
                    var p = args.FirstOrDefault() ?? string.Empty;
                    return WidgetSubcommands.Where(s => s.StartsWith(p, StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                if (args.Count == 2 && args[0].ToLowerInvariant() is "clock" or "calendar" or "todo")
                {
                    return ToggleModes
                        .Where(m => m.StartsWith(args[1], StringComparison.OrdinalIgnoreCase))
                        .Select(m => $"{args[0].ToLowerInvariant()} {m}")
                        .ToArray();
                }
                return [];
            }));

        reg.Register(new CommandDefinition(
            "lock",
            [],
            "lock windows",
            "lock",
            (cmd, env) => HandleSimplePowerCommand(cmd, env, SystemPowerAction.Lock, "lock", closeTerminal: true, quitApplication: false)));

        reg.Register(new CommandDefinition(
            "sleep",
            ["suspend"],
            "sleep pc",
            "sleep",
            (cmd, env) => HandleSimplePowerCommand(cmd, env, SystemPowerAction.Sleep, "sleep", closeTerminal: true, quitApplication: false)));

        reg.Register(new CommandDefinition(
            "hibernate",
            [],
            "hibernate pc",
            "hibernate",
            (cmd, env) => HandleSimplePowerCommand(cmd, env, SystemPowerAction.Hibernate, "hibernate", closeTerminal: true, quitApplication: false)));

        reg.Register(new CommandDefinition(
            "shutdown",
            ["poweroff"],
            "shutdown pc",
            "shutdown [seconds|now|cancel]",
            (cmd, env) => HandleTimedPowerCommand(cmd, env, SystemPowerAction.Shutdown, "shutdown"),
            (args, _) => CompletePowerArg(args)));

        reg.Register(new CommandDefinition(
            "restart",
            ["reboot"],
            "restart pc",
            "restart [seconds|now|cancel]",
            (cmd, env) => HandleTimedPowerCommand(cmd, env, SystemPowerAction.Restart, "restart"),
            (args, _) => CompletePowerArg(args)));

        reg.Register(new CommandDefinition(
            "signout",
            ["logoff", "logout"],
            "sign out windows",
            "signout",
            (cmd, env) => HandleSimplePowerCommand(cmd, env, SystemPowerAction.SignOut, "signout", closeTerminal: false, quitApplication: true)));

        RegisterEasterEggs(reg);

        return reg;
    }

    private static void RegisterEasterEggs(CommandRegistry reg)
    {
        reg.Register(new CommandDefinition(
            "whoami",
            [],
            "secret",
            "whoami",
            (_, env) => new CommandExecutionResult([
                new CommandOutputLine($"{env.Settings.Terminal.PromptUser} -- architect of {env.Settings.Terminal.PromptHost}.", CommandOutputSeverity.Info)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "ver",
            ["uname"],
            "secret",
            "ver",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("KAROS 1.0 [Win32/WebView2 Retro Edition] :: build 1995.08", CommandOutputSeverity.Info)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "karos",
            ["credits"],
            "secret",
            "karos",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("KAROS = Kartik + OS. Zero clutter, icons still clickable.", CommandOutputSeverity.Info)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "sudo",
            [],
            "secret",
            "sudo",
            (_, env) => new CommandExecutionResult([
                new CommandOutputLine($"{env.Settings.Terminal.PromptUser} is not in the sudoers file. C:\\Windows has been notified.", CommandOutputSeverity.Warning)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "coffee",
            ["tea"],
            "secret",
            "coffee",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("   ( ("),
                new CommandOutputLine("  |___|]  karos brew: 200 OK", CommandOutputSeverity.Success)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "42",
            [],
            "secret",
            "42",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("the answer to life, the universe, and why desktop icons stay clickable.", CommandOutputSeverity.Info)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "xyzzy",
            [],
            "secret",
            "xyzzy",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("nothing happens. (classic.)", CommandOutputSeverity.Info)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "iddqd",
            [],
            "secret",
            "iddqd",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("degreelessness mode enabled. tasks still require clicking O.", CommandOutputSeverity.Success)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "konami",
            [],
            "secret",
            "konami",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("+30 productivity lives. (no extra widgets spawned.)", CommandOutputSeverity.Success)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "ping",
            [],
            "secret",
            "ping",
            (_, _) => new CommandExecutionResult([
                new CommandOutputLine("reply from karos: time<1ms TTL=64 (100% offline)", CommandOutputSeverity.Info)
            ]),
            Hidden: true));

        reg.Register(new CommandDefinition(
            "rm",
            ["format"],
            "secret",
            "rm",
            (cmd, _) => new CommandExecutionResult([
                new CommandOutputLine(
                    cmd.Verb.Equals("format", StringComparison.OrdinalIgnoreCase)
                        ? "formatting C:... just kidding. karos refuses to erase Windows."
                        : "access denied. karos prefers to keep existing.",
                    CommandOutputSeverity.Warning)
            ]),
            Hidden: true));
    }

    private static CommandExecutionResult HandleHelp(ParsedCommand cmd, CommandRegistry reg)
    {
        if (cmd.Args.Count > 0)
        {
            var target = cmd.Args[0];
            if (!reg.TryGetCommand(target, out var def) || def is null)
            {
                return new CommandExecutionResult([new CommandOutputLine($"no help for '{target}'", CommandOutputSeverity.Error)]);
            }

            var aliases = def.Aliases.Count > 0 ? $" ({string.Join(",", def.Aliases)})" : string.Empty;
            return new CommandExecutionResult([
                new CommandOutputLine($"{def.Name}{aliases}: {def.Usage}", CommandOutputSeverity.Info)
            ]);
        }

        var lines = new List<CommandOutputLine>();
        foreach (var def in reg.GetAllCommands().Where(c => !c.Hidden))
        {
            lines.Add(new CommandOutputLine($"  {def.Name,-11} {def.Summary}"));
        }
        lines.Add(new CommandOutputLine("  <alias>     launch app (e.g. code, ps, brave, whatsapp)", CommandOutputSeverity.Info));
        return new CommandExecutionResult(lines);
    }

    private static CommandExecutionResult HandleListDirectory(ParsedCommand cmd, ICommandEnvironment env)
    {
        string targetDir = env.CurrentDirectory;
        if (cmd.Args.Count > 0)
        {
            var res = SmartPathResolver.ResolveDirectory(env.CurrentDirectory, cmd.Args);
            if (res.Status != PathResolutionStatus.Success)
            {
                return new CommandExecutionResult([new CommandOutputLine(res.ErrorMessage, CommandOutputSeverity.Error)]);
            }
            targetDir = res.ResolvedPath;
        }

        var info = new DirectoryInfo(targetDir);
        if (!info.Exists)
        {
            return new CommandExecutionResult([new CommandOutputLine($"not found: {targetDir}", CommandOutputSeverity.Error)]);
        }

        var lines = new List<CommandOutputLine>
        {
            new(info.FullName, CommandOutputSeverity.Info)
        };

        foreach (var dir in info.GetDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Take(200))
        {
            lines.Add(new CommandOutputLine($"  [DIR]  {dir.Name}"));
        }

        foreach (var file in info.GetFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(200))
        {
            lines.Add(new CommandOutputLine($"  {file.Length,10:N0}  {file.Name}"));
        }

        return new CommandExecutionResult(lines);
    }

    private static CommandExecutionResult HandleChangeDirectory(ParsedCommand cmd, ICommandEnvironment env)
    {
        if (cmd.Args.Count == 0)
        {
            return new CommandExecutionResult([new CommandOutputLine(env.CurrentDirectory, CommandOutputSeverity.Info)]);
        }

        var resolved = SmartPathResolver.ResolveDirectory(env.CurrentDirectory, cmd.Args);
        if (resolved.Status != PathResolutionStatus.Success)
        {
            return new CommandExecutionResult([new CommandOutputLine(resolved.ErrorMessage, CommandOutputSeverity.Error)]);
        }

        env.CurrentDirectory = resolved.ResolvedPath;
        env.Shell.OpenFolderInExplorer(resolved.ResolvedPath);
        return new CommandExecutionResult([new CommandOutputLine(resolved.ResolvedPath, CommandOutputSeverity.Success)]);
    }

    private static CommandExecutionResult HandleOpenPathOrApp(ParsedCommand cmd, ICommandEnvironment env)
    {
        if (cmd.Args.Count == 0)
        {
            return new CommandExecutionResult([new CommandOutputLine("usage: open <path|app>", CommandOutputSeverity.Warning)]);
        }

        var raw = cmd.Args.Count == 1 ? cmd.Args[0] : cmd.Remainder;
        var resolved = SmartPathResolver.ResolveTargetPath(env.CurrentDirectory, raw);
        if (resolved.Status == PathResolutionStatus.Success)
        {
            env.Shell.OpenFileOrFolder(resolved.ResolvedPath);
            return new CommandExecutionResult([new CommandOutputLine($"opened {resolved.ResolvedPath}", CommandOutputSeverity.Success)]);
        }

        var dirFallback = SmartPathResolver.ResolveDirectory(env.CurrentDirectory, cmd.Args);
        if (dirFallback.Status == PathResolutionStatus.Success)
        {
            env.Shell.OpenFileOrFolder(dirFallback.ResolvedPath);
            return new CommandExecutionResult([new CommandOutputLine($"opened {dirFallback.ResolvedPath}", CommandOutputSeverity.Success)]);
        }

        if (CommandRegistry.TryResolveAliasOrApp(raw, env, out var appName, out var appErr))
        {
            return new CommandExecutionResult([new CommandOutputLine($"launched {appName}", CommandOutputSeverity.Success)]);
        }

        var msg = !string.IsNullOrEmpty(appErr) ? appErr : $"not found: {raw}";
        return new CommandExecutionResult([new CommandOutputLine(msg, CommandOutputSeverity.Error)]);
    }

    private static CommandExecutionResult HandleMakeDirectory(ParsedCommand cmd, ICommandEnvironment env)
    {
        if (cmd.Args.Count == 0)
        {
            return new CommandExecutionResult([new CommandOutputLine("usage: mkdir <name>", CommandOutputSeverity.Warning)]);
        }

        var raw = cmd.Args.Count == 1 ? cmd.Args[0] : cmd.Remainder;
        var fullPath = Path.IsPathRooted(raw)
            ? Path.GetFullPath(raw)
            : Path.GetFullPath(Path.Combine(env.CurrentDirectory, raw));

        if (Directory.Exists(fullPath))
        {
            return new CommandExecutionResult([new CommandOutputLine($"exists: {fullPath}", CommandOutputSeverity.Warning)]);
        }

        Directory.CreateDirectory(fullPath);
        return new CommandExecutionResult([new CommandOutputLine($"created {fullPath}", CommandOutputSeverity.Success)]);
    }

    private static CommandExecutionResult HandleTodo(ParsedCommand cmd, ICommandEnvironment env)
    {
        var sub = cmd.Args.Count > 0 ? cmd.Args[0].ToLowerInvariant() : "list";

        if (sub == "list")
        {
            var tasks = env.GetActiveTasks();
            if (tasks.Count == 0)
            {
                return new CommandExecutionResult([new CommandOutputLine("no tasks", CommandOutputSeverity.Info)]);
            }
            return new CommandExecutionResult(tasks.Select(t => new CommandOutputLine($"  [{t.Id}] {t.Text}")).ToArray());
        }

        if (sub == "add")
        {
            var text = ExtractAfterSubcommand(cmd.Remainder, "add");
            if (string.IsNullOrWhiteSpace(text))
            {
                return new CommandExecutionResult([new CommandOutputLine("usage: todo add <text>", CommandOutputSeverity.Warning)]);
            }
            var created = env.AddTask(text);
            return new CommandExecutionResult([new CommandOutputLine($"added [{created.Id}]", CommandOutputSeverity.Success)]);
        }

        if (sub is "done" or "complete")
        {
            if (cmd.Args.Count < 2 || !long.TryParse(cmd.Args[1], out long id))
            {
                return new CommandExecutionResult([new CommandOutputLine("usage: todo done <id>", CommandOutputSeverity.Warning)]);
            }
            var log = env.CompleteTask(id);
            return log is null
                ? new CommandExecutionResult([new CommandOutputLine($"not found [{id}]", CommandOutputSeverity.Error)])
                : new CommandExecutionResult([new CommandOutputLine($"done [{id}]", CommandOutputSeverity.Success)]);
        }

        if (sub is "del" or "delete" or "rm")
        {
            if (cmd.Args.Count < 2 || !long.TryParse(cmd.Args[1], out long id))
            {
                return new CommandExecutionResult([new CommandOutputLine("usage: todo del <id>", CommandOutputSeverity.Warning)]);
            }
            return env.DeleteTask(id)
                ? new CommandExecutionResult([new CommandOutputLine($"deleted [{id}]", CommandOutputSeverity.Success)])
                : new CommandExecutionResult([new CommandOutputLine($"not found [{id}]", CommandOutputSeverity.Error)]);
        }

        if (sub == "edit")
        {
            if (cmd.Args.Count < 3 || !long.TryParse(cmd.Args[1], out long id))
            {
                return new CommandExecutionResult([new CommandOutputLine("usage: todo edit <id> <text>", CommandOutputSeverity.Warning)]);
            }
            var newText = string.Join(' ', cmd.Args.Skip(2));
            return env.UpdateTask(id, newText)
                ? new CommandExecutionResult([new CommandOutputLine($"updated [{id}]", CommandOutputSeverity.Success)])
                : new CommandExecutionResult([new CommandOutputLine($"not found [{id}]", CommandOutputSeverity.Error)]);
        }

        return new CommandExecutionResult([new CommandOutputLine("usage: todo [list|add|done|edit|del]", CommandOutputSeverity.Warning)]);
    }

    private static CommandExecutionResult HandleLogs(ParsedCommand cmd, ICommandEnvironment env)
    {
        int limit = 50;
        if (cmd.Args.Count > 0 && int.TryParse(cmd.Args[0], out int parsedLimit))
        {
            limit = Math.Clamp(parsedLimit, 1, 500);
        }

        var logs = env.GetCompletedLogs(limit);
        if (logs.Count == 0)
        {
            return new CommandExecutionResult([new CommandOutputLine("no logs", CommandOutputSeverity.Info)]);
        }

        return new CommandExecutionResult(logs
            .Select(log => new CommandOutputLine($"  [{log.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}] {log.Text}"))
            .ToArray());
    }

    private static CommandExecutionResult HandleColor(ParsedCommand cmd, ICommandEnvironment env)
    {
        if (cmd.Args.Count == 0)
        {
            var a = env.Settings.Appearance;
            var t = env.Settings.Terminal;
            return new CommandExecutionResult([
                new CommandOutputLine($"desktop={a.DesktopBackground}/{a.DesktopForeground} panel={a.PanelBackground}/{a.PanelForeground}", CommandOutputSeverity.Info),
                new CommandOutputLine($"border={a.BorderColor} accent={a.AccentColor} term={t.BackgroundColor}/{t.ForegroundColor}", CommandOutputSeverity.Info)
            ]);
        }

        if (cmd.Args.Count == 1)
        {
            var arg = cmd.Args[0];
            if (arg.Equals("reset", StringComparison.OrdinalIgnoreCase))
            {
                env.ResetColors();
                return new CommandExecutionResult([new CommandOutputLine("colors reset", CommandOutputSeverity.Success)]);
            }

            if (ColorService.TryParseCmdColorCode(arg, out var cmdBg, out var cmdFg))
            {
                env.UpdateSettings(s =>
                {
                    s.Terminal.BackgroundColor = cmdBg;
                    s.Terminal.ForegroundColor = cmdFg;
                });
                return new CommandExecutionResult([new CommandOutputLine($"term={cmdBg}/{cmdFg}", CommandOutputSeverity.Success)]);
            }

            return new CommandExecutionResult([new CommandOutputLine("usage: color <0A|role #hex|reset>", CommandOutputSeverity.Warning)]);
        }

        var role = cmd.Args[0].ToLowerInvariant();
        var value = cmd.Args[1];

        bool isAuto = value.Equals("auto", StringComparison.OrdinalIgnoreCase);
        string hex = string.Empty;
        if (!isAuto && !ColorService.TryNormalizeHexColor(value, out hex))
        {
            return new CommandExecutionResult([new CommandOutputLine($"invalid color '{value}'", CommandOutputSeverity.Error)]);
        }

        switch (role)
        {
            case "desktop-bg" when !isAuto:
                env.UpdateSettings(s => { s.Appearance.DesktopBackground = hex; s.Appearance.BackgroundMode = "solid"; });
                return Ok(role, hex);
            case "desktop-fg":
                env.UpdateSettings(s => s.Appearance.DesktopForeground = isAuto ? "auto" : hex);
                return Ok(role, isAuto ? "auto" : hex);
            case "panel-bg" when !isAuto:
                env.UpdateSettings(s => s.Appearance.PanelBackground = hex);
                return Ok(role, hex);
            case "panel-fg":
                env.UpdateSettings(s => s.Appearance.PanelForeground = isAuto ? "auto" : hex);
                return Ok(role, isAuto ? "auto" : hex);
            case "terminal-bg" when !isAuto:
                env.UpdateSettings(s => s.Terminal.BackgroundColor = hex);
                return Ok(role, hex);
            case "terminal-fg":
                env.UpdateSettings(s => s.Terminal.ForegroundColor = isAuto ? ColorService.GetAutoContrastForeground(s.Terminal.BackgroundColor) : hex);
                return Ok(role, env.Settings.Terminal.ForegroundColor);
            case "border" when !isAuto:
                env.UpdateSettings(s => s.Appearance.BorderColor = hex);
                return Ok(role, hex);
            case "accent" when !isAuto:
                env.UpdateSettings(s => s.Appearance.AccentColor = hex);
                return Ok(role, hex);
            default:
                return new CommandExecutionResult([new CommandOutputLine($"invalid role/value: {role}", CommandOutputSeverity.Error)]);
        }

        static CommandExecutionResult Ok(string r, string val) =>
            new([new CommandOutputLine($"{r} -> {val}", CommandOutputSeverity.Success)]);
    }

    private static CommandExecutionResult HandleBackground(ParsedCommand cmd, ICommandEnvironment env)
    {
        var sub = cmd.Args.Count > 0 ? cmd.Args[0].ToLowerInvariant() : "status";
        if (sub == "status")
        {
            var a = env.Settings.Appearance;
            return new CommandExecutionResult([new CommandOutputLine($"{a.BackgroundMode} {a.DesktopBackground} {a.BackgroundImageFileName} ({a.ImageFit})", CommandOutputSeverity.Info)]);
        }

        if (sub == "solid" && cmd.Args.Count >= 2)
        {
            if (!ColorService.TryNormalizeHexColor(cmd.Args[1], out var hex))
            {
                return new CommandExecutionResult([new CommandOutputLine("invalid hex color", CommandOutputSeverity.Error)]);
            }
            env.UpdateSettings(s => { s.Appearance.BackgroundMode = "solid"; s.Appearance.DesktopBackground = hex; });
            return new CommandExecutionResult([new CommandOutputLine($"bg -> {hex}", CommandOutputSeverity.Success)]);
        }

        if (sub == "image" && cmd.Args.Count >= 2)
        {
            var rawPath = ExtractAfterSubcommand(cmd.Remainder, "image").Trim('"');
            var resolved = SmartPathResolver.ResolveTargetPath(env.CurrentDirectory, rawPath);
            var target = resolved.Status == PathResolutionStatus.Success ? resolved.ResolvedPath : rawPath;
            var importedName = env.ImportWallpaper(target);
            return new CommandExecutionResult([new CommandOutputLine($"bg image -> {importedName}", CommandOutputSeverity.Success)]);
        }

        if (sub == "fit" && cmd.Args.Count >= 2)
        {
            var mode = cmd.Args[1].ToLowerInvariant();
            if (!FitModes.Contains(mode))
            {
                return new CommandExecutionResult([new CommandOutputLine($"fit: {string.Join("|", FitModes)}", CommandOutputSeverity.Error)]);
            }
            env.UpdateSettings(s => s.Appearance.ImageFit = mode);
            return new CommandExecutionResult([new CommandOutputLine($"fit -> {mode}", CommandOutputSeverity.Success)]);
        }

        return new CommandExecutionResult([new CommandOutputLine("usage: bg [status|solid #hex|image path|fit mode]", CommandOutputSeverity.Warning)]);
    }

    private static CommandExecutionResult HandleAlias(ParsedCommand cmd, ICommandEnvironment env)
    {
        if (cmd.Args.Count == 0)
        {
            return new CommandExecutionResult(env.Settings.AppAliases
                .OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new CommandOutputLine($"  {kv.Key,-11} -> {kv.Value}"))
                .ToArray());
        }

        var sub = cmd.Args[0].ToLowerInvariant();
        if (sub == "reset")
        {
            env.UpdateSettings(s => s.AppAliases = KarosSettings.CreateDefaultAppAliases());
            return new CommandExecutionResult([new CommandOutputLine("aliases reset", CommandOutputSeverity.Success)]);
        }

        if (sub == "del" && cmd.Args.Count >= 2)
        {
            var key = cmd.Args[1].Trim().ToLowerInvariant();
            bool removed = false;
            env.UpdateSettings(s => removed = s.AppAliases.Remove(key));
            return removed
                ? new CommandExecutionResult([new CommandOutputLine($"removed alias '{key}'", CommandOutputSeverity.Success)])
                : new CommandExecutionResult([new CommandOutputLine($"not found '{key}'", CommandOutputSeverity.Error)]);
        }

        if (sub == "add" && cmd.Args.Count >= 3)
        {
            var key = cmd.Args[1].Trim().ToLowerInvariant();
            var target = string.Join(' ', cmd.Args.Skip(2)).Trim('"');
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(target))
            {
                return new CommandExecutionResult([new CommandOutputLine("usage: alias add <name> <target>", CommandOutputSeverity.Warning)]);
            }
            env.UpdateSettings(s => s.AppAliases[key] = target);
            return new CommandExecutionResult([new CommandOutputLine($"{key} -> {target}", CommandOutputSeverity.Success)]);
        }

        return new CommandExecutionResult([new CommandOutputLine("usage: alias [add <key> <target>|del <key>|reset]", CommandOutputSeverity.Warning)]);
    }

    private static CommandExecutionResult HandleApps(ParsedCommand cmd, ICommandEnvironment env)
    {
        var filter = cmd.Args.Count > 0 ? string.Join(' ', cmd.Args) : string.Empty;
        var apps = env.Shell.GetInstalledApps()
            .Where(a => string.IsNullOrEmpty(filter) || a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(40)
            .ToArray();

        if (apps.Length == 0)
        {
            return new CommandExecutionResult([new CommandOutputLine("no matching apps", CommandOutputSeverity.Info)]);
        }

        return new CommandExecutionResult(apps.Select(a => new CommandOutputLine($"  {a.Name}")).ToArray());
    }

    private static CommandExecutionResult HandlePrompt(ParsedCommand cmd, ICommandEnvironment env)
    {
        if (cmd.Args.Count == 0)
        {
            return new CommandExecutionResult([
                new CommandOutputLine($"{env.Settings.Terminal.PromptUser}@{env.Settings.Terminal.PromptHost}:$ ({env.CurrentDirectory})", CommandOutputSeverity.Info)
            ]);
        }

        var sub = cmd.Args[0].ToLowerInvariant();
        if (sub == "reset")
        {
            env.UpdateSettings(s => { s.Terminal.PromptUser = "kartik"; s.Terminal.PromptHost = "karos"; });
            return new CommandExecutionResult([new CommandOutputLine("kartik@karos:$", CommandOutputSeverity.Success)]);
        }

        if (sub == "user" && cmd.Args.Count >= 2)
        {
            var val = cmd.Args[1].Trim();
            if (string.IsNullOrEmpty(val)) return new CommandExecutionResult([new CommandOutputLine("empty user", CommandOutputSeverity.Error)]);
            env.UpdateSettings(s => s.Terminal.PromptUser = val);
            return new CommandExecutionResult([new CommandOutputLine($"user -> {val}", CommandOutputSeverity.Success)]);
        }

        if (sub == "host" && cmd.Args.Count >= 2)
        {
            var val = cmd.Args[1].Trim();
            if (string.IsNullOrEmpty(val)) return new CommandExecutionResult([new CommandOutputLine("empty host", CommandOutputSeverity.Error)]);
            env.UpdateSettings(s => s.Terminal.PromptHost = val);
            return new CommandExecutionResult([new CommandOutputLine($"host -> {val}", CommandOutputSeverity.Success)]);
        }

        return new CommandExecutionResult([new CommandOutputLine("usage: prompt [user <name>|host <name>|reset]", CommandOutputSeverity.Warning)]);
    }

    private static CommandExecutionResult HandleWidgets(ParsedCommand cmd, ICommandEnvironment env)
    {
        var w = env.Settings.Widgets;
        var sub = cmd.Args.Count > 0 ? cmd.Args[0].ToLowerInvariant() : "status";

        if (sub == "status")
        {
            return new CommandExecutionResult([
                new CommandOutputLine(
                    $"widgets={StateWord(w.ShowWidgets)} clock={StateWord(w.ShowClock)} calendar={StateWord(w.ShowCalendar)} todo={StateWord(w.ShowTodo)}",
                    CommandOutputSeverity.Info)
            ]);
        }

        if (sub is "on" or "off" or "toggle")
        {
            bool next = ApplyToggle(w.ShowWidgets, sub);
            env.UpdateSettings(s => s.Widgets.ShowWidgets = next);
            return new CommandExecutionResult([new CommandOutputLine($"widgets -> {StateWord(next)}", CommandOutputSeverity.Success)]);
        }

        if (sub is "clock" or "calendar" or "todo")
        {
            var mode = cmd.Args.Count >= 2 ? cmd.Args[1].ToLowerInvariant() : "toggle";
            if (mode is not ("on" or "off" or "toggle"))
            {
                return new CommandExecutionResult([new CommandOutputLine($"usage: widgets {sub} [on|off|toggle]", CommandOutputSeverity.Warning)]);
            }

            bool next = false;
            env.UpdateSettings(s =>
            {
                next = sub switch
                {
                    "clock" => s.Widgets.ShowClock = ApplyToggle(s.Widgets.ShowClock, mode),
                    "calendar" => s.Widgets.ShowCalendar = ApplyToggle(s.Widgets.ShowCalendar, mode),
                    _ => s.Widgets.ShowTodo = ApplyToggle(s.Widgets.ShowTodo, mode)
                };
                if (next && !s.Widgets.ShowWidgets)
                {
                    s.Widgets.ShowWidgets = true;
                }
            });
            return new CommandExecutionResult([new CommandOutputLine($"{sub} -> {StateWord(next)}", CommandOutputSeverity.Success)]);
        }

        return new CommandExecutionResult([new CommandOutputLine("usage: widgets [status|on|off|toggle|clock|calendar|todo]", CommandOutputSeverity.Warning)]);

        static bool ApplyToggle(bool current, string mode) => mode switch
        {
            "on" => true,
            "off" => false,
            _ => !current
        };

        static string StateWord(bool value) => value ? "on" : "off";
    }

    private static CommandExecutionResult HandleSimplePowerCommand(
        ParsedCommand cmd,
        ICommandEnvironment env,
        SystemPowerAction action,
        string usageName,
        bool closeTerminal,
        bool quitApplication)
    {
        if (cmd.Args.Count > 0)
        {
            return new CommandExecutionResult([new CommandOutputLine($"usage: {usageName}", CommandOutputSeverity.Warning)]);
        }

        if (env.Shell.TryExecutePowerAction(action, 0, out var msg, out var err))
        {
            return new CommandExecutionResult(
                [new CommandOutputLine(msg, CommandOutputSeverity.Success)],
                CloseTerminal: closeTerminal,
                QuitApplication: quitApplication);
        }

        return new CommandExecutionResult([new CommandOutputLine(err, CommandOutputSeverity.Error)]);
    }

    private static CommandExecutionResult HandleTimedPowerCommand(
        ParsedCommand cmd,
        ICommandEnvironment env,
        SystemPowerAction action,
        string verbName)
    {
        var effectiveAction = action;
        int delaySeconds = 0;

        if (cmd.Args.Count > 1)
        {
            return new CommandExecutionResult([new CommandOutputLine($"usage: {verbName} [seconds|now|cancel]", CommandOutputSeverity.Warning)]);
        }

        if (cmd.Args.Count == 1)
        {
            var arg = cmd.Args[0].Trim().ToLowerInvariant();
            if (arg is "cancel" or "abort" or "/a" or "-a")
            {
                effectiveAction = SystemPowerAction.CancelShutdown;
            }
            else if (arg == "now")
            {
                delaySeconds = 0;
            }
            else if (int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs) &&
                     secs >= 0 && secs <= 315_360_000)
            {
                delaySeconds = secs;
            }
            else
            {
                return new CommandExecutionResult([new CommandOutputLine($"usage: {verbName} [seconds|now|cancel]", CommandOutputSeverity.Warning)]);
            }
        }

        if (env.Shell.TryExecutePowerAction(effectiveAction, delaySeconds, out var msg, out var err))
        {
            bool quitNow = effectiveAction != SystemPowerAction.CancelShutdown && delaySeconds == 0;
            return new CommandExecutionResult(
                [new CommandOutputLine(msg, CommandOutputSeverity.Success)],
                QuitApplication: quitNow);
        }

        return new CommandExecutionResult([new CommandOutputLine(err, CommandOutputSeverity.Error)]);
    }

    private static IReadOnlyList<string> CompletePowerArg(IReadOnlyList<string> args)
    {
        if (args.Count > 1) return [];
        var p = args.FirstOrDefault() ?? string.Empty;
        return PowerSubcommands.Where(s => s.StartsWith(p, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private static string ExtractAfterSubcommand(string remainder, string sub)
    {
        var trimmed = remainder.TrimStart();
        if (trimmed.StartsWith(sub, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed[sub.Length..].TrimStart();
        }
        return trimmed;
    }

    private static IReadOnlyList<string> CompleteDirectoryArg(IReadOnlyList<string> args, ICommandEnvironment env)
        => CompleteEntries(args, env, directoriesOnly: true);

    private static IReadOnlyList<string> CompletePathArg(IReadOnlyList<string> args, ICommandEnvironment env)
        => CompleteEntries(args, env, directoriesOnly: false);

    private static IReadOnlyList<string> CompleteOpenArg(IReadOnlyList<string> args, ICommandEnvironment env)
    {
        if (args.Count != 1) return [];
        var p = args[0];
        var aliases = env.Settings.AppAliases.Keys.Where(k => k.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        var files = CompleteEntries(args, env, directoriesOnly: false);
        return aliases.Concat(files).Distinct(StringComparer.OrdinalIgnoreCase).Take(15).ToArray();
    }

    private static IReadOnlyList<string> CompleteEntries(IReadOnlyList<string> args, ICommandEnvironment env, bool directoriesOnly)
    {
        if (args.Count != 1) return [];
        var prefix = args[0];
        try
        {
            string searchDir;
            string namePrefix;
            string basePrefix;

            if (Path.IsPathRooted(prefix))
            {
                var dir = Path.GetDirectoryName(prefix);
                searchDir = string.IsNullOrEmpty(dir) ? Path.GetPathRoot(prefix) ?? env.CurrentDirectory : dir;
                namePrefix = Path.GetFileName(prefix);
                basePrefix = searchDir.EndsWith('\\') ? searchDir : searchDir + "\\";
            }
            else
            {
                searchDir = env.CurrentDirectory;
                namePrefix = prefix;
                basePrefix = string.Empty;
            }

            if (!Directory.Exists(searchDir)) return [];

            var entries = directoriesOnly
                ? Directory.EnumerateDirectories(searchDir)
                : Directory.EnumerateFileSystemEntries(searchDir);

            return entries
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n) && n.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                .Take(15)
                .Select(n =>
                {
                    var full = basePrefix + n;
                    return full.Contains(' ') ? $"\"{full}\"" : full;
                })
                .ToArray();
        }
        catch
        {
            return [];
        }
    }
}
