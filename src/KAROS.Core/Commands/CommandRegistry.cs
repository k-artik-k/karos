using KAROS.Core.Models;

namespace KAROS.Core.Commands;

public enum CommandOutputSeverity
{
    Normal,
    Info,
    Success,
    Warning,
    Error
}

public sealed record CommandOutputLine(string Text, CommandOutputSeverity Severity = CommandOutputSeverity.Normal);

public sealed record CommandExecutionResult(
    IReadOnlyList<CommandOutputLine> Lines,
    bool ClearTerminal = false,
    bool CloseTerminal = false,
    bool OpenSettings = false,
    bool QuitApplication = false);

public sealed record InstalledAppEntry(string Name, string LaunchTarget);

public enum SystemPowerAction
{
    Lock,
    Sleep,
    Hibernate,
    Shutdown,
    Restart,
    SignOut,
    CancelShutdown
}

public interface IShellActions
{
    void OpenFolderInExplorer(string directoryPath);
    void OpenFileOrFolder(string path);
    void OpenCalculator();
    bool TryLaunchApp(string queryOrTarget, out string launchedName, out string errorMessage);
    IReadOnlyList<InstalledAppEntry> GetInstalledApps();
    bool TryExecutePowerAction(SystemPowerAction action, int delaySeconds, out string message, out string errorMessage);
}

public interface ICommandEnvironment
{
    string CurrentDirectory { get; set; }
    KarosSettings Settings { get; }
    void UpdateSettings(Action<KarosSettings> mutator);
    void ResetColors();
    string ImportWallpaper(string sourcePath);
    IReadOnlyList<TodoTask> GetActiveTasks();
    TodoTask AddTask(string text);
    bool UpdateTask(long id, string newText);
    bool DeleteTask(long id);
    CompletedTaskLog? CompleteTask(long id);
    IReadOnlyList<CompletedTaskLog> GetCompletedLogs(int limit = 100);
    IShellActions Shell { get; }
}

public sealed record CommandDefinition(
    string Name,
    IReadOnlyList<string> Aliases,
    string Summary,
    string Usage,
    Func<ParsedCommand, ICommandEnvironment, CommandExecutionResult> Handler,
    Func<IReadOnlyList<string>, ICommandEnvironment, IReadOnlyList<string>>? SubcommandCompleter = null,
    bool Hidden = false);

/// <summary>
/// Explicit command registry with case-insensitive lookup, app alias launch resolution, and autocomplete.
/// No arbitrary PowerShell or cmd.exe passthrough exists.
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandDefinition> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CommandDefinition> _ordered = [];

    public void Register(CommandDefinition definition)
    {
        _ordered.Add(definition);
        _byName[definition.Name] = definition;
        foreach (var alias in definition.Aliases)
        {
            _byName[alias] = definition;
        }
    }

    public IReadOnlyList<CommandDefinition> GetAllCommands() => _ordered;

    public bool TryGetCommand(string verb, out CommandDefinition? definition)
        => _byName.TryGetValue(verb, out definition);

    public CommandExecutionResult Execute(string? rawInput, ICommandEnvironment env)
    {
        var parsed = CommandParser.Parse(rawInput);
        if (parsed is null)
        {
            return new CommandExecutionResult([]);
        }

        if (_byName.TryGetValue(parsed.Verb, out var def))
        {
            try
            {
                return def.Handler(parsed, env);
            }
            catch (Exception ex)
            {
                return new CommandExecutionResult(
                [
                    new CommandOutputLine($"error: {ex.Message}", CommandOutputSeverity.Error)
                ]);
            }
        }

        // Check app aliases / installed Start Menu & Store apps cleanly
        var appQuery = parsed.Args.Count == 0 ? parsed.Verb : parsed.RawInput;
        if (TryResolveAliasOrApp(appQuery, env, out var launchedName, out var appError))
        {
            return new CommandExecutionResult([
                new CommandOutputLine($"launched {launchedName}", CommandOutputSeverity.Success)
            ]);
        }

        if (!string.IsNullOrEmpty(appError))
        {
            return new CommandExecutionResult([new CommandOutputLine(appError, CommandOutputSeverity.Error)]);
        }

        var suggestions = _ordered
            .Select(c => c.Name)
            .Concat(env.Settings.AppAliases.Keys)
            .Where(n => n.StartsWith(parsed.Verb, StringComparison.OrdinalIgnoreCase) ||
                        n.Contains(parsed.Verb, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToArray();

        var hint = suggestions.Length > 0
            ? $" try: {string.Join(", ", suggestions)}"
            : " type 'help'";

        return new CommandExecutionResult([
            new CommandOutputLine($"unknown '{parsed.Verb}'.{hint}", CommandOutputSeverity.Error)
        ]);
    }

    public static bool TryResolveAliasOrApp(
        string query,
        ICommandEnvironment env,
        out string launchedName,
        out string errorMessage)
    {
        launchedName = string.Empty;
        errorMessage = string.Empty;

        var key = query.Trim();
        if (string.IsNullOrEmpty(key)) return false;

        if (env.Settings.AppAliases.TryGetValue(key, out var mappedTarget) && !string.IsNullOrWhiteSpace(mappedTarget))
        {
            if (File.Exists(mappedTarget))
            {
                env.Shell.OpenFileOrFolder(mappedTarget);
                launchedName = Path.GetFileNameWithoutExtension(mappedTarget);
                return true;
            }
            return env.Shell.TryLaunchApp(mappedTarget, out launchedName, out errorMessage);
        }

        return env.Shell.TryLaunchApp(key, out launchedName, out errorMessage);
    }

    public IReadOnlyList<string> GetSuggestions(string input, ICommandEnvironment env)
    {
        var raw = input ?? string.Empty;
        var trimmedStart = raw.TrimStart();
        if (string.IsNullOrEmpty(trimmedStart))
        {
            return _ordered.Where(c => !c.Hidden).Select(c => c.Name).ToArray();
        }

        bool endsWithSpace = char.IsWhiteSpace(raw[^1]);
        var tokens = CommandParser.Tokenize(trimmedStart, out _);
        if (tokens.Count == 0)
        {
            return [];
        }

        if (tokens.Count == 1 && !endsWithSpace)
        {
            var prefix = tokens[0];
            return _ordered
                .Where(c => !c.Hidden)
                .SelectMany(c => new[] { c.Name }.Concat(c.Aliases))
                .Concat(env.Settings.AppAliases.Keys)
                .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        if (!_byName.TryGetValue(tokens[0], out var def))
        {
            return [];
        }

        var args = tokens.Skip(1).ToList();
        if (endsWithSpace)
        {
            args.Add(string.Empty);
        }

        if (def.SubcommandCompleter is not null)
        {
            return def.SubcommandCompleter(args, env)
                .Select(sub => $"{tokens[0]} {sub}".TrimEnd())
                .ToArray();
        }

        return [];
    }
}
