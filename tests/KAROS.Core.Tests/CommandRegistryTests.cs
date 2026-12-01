using KAROS.Core.Commands;
using KAROS.Core.Models;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Core.Tasks;

namespace KAROS.Core.Tests;

public class CommandRegistryTests
{
    private sealed class FakeShellActions : IShellActions
    {
        public List<string> OpenedExplorerDirs { get; } = [];
        public List<string> OpenedTargets { get; } = [];
        public List<string> LaunchedApps { get; } = [];
        public List<(SystemPowerAction Action, int DelaySeconds)> ExecutedPowerActions { get; } = [];
        public int CalculatorLaunchCount { get; private set; }

        public IReadOnlyList<InstalledAppEntry> InstalledApps { get; } =
        [
            new("Visual Studio Code", "Microsoft.VisualStudioCode"),
            new("Adobe Photoshop 2022", "Photoshop.2022"),
            new("Brave", "Brave"),
            new("WhatsApp", "5319275A.WhatsAppDesktop!App")
        ];

        public void OpenFolderInExplorer(string directoryPath) => OpenedExplorerDirs.Add(directoryPath);
        public void OpenFileOrFolder(string path) => OpenedTargets.Add(path);
        public void OpenCalculator() => CalculatorLaunchCount++;
        public IReadOnlyList<InstalledAppEntry> GetInstalledApps() => InstalledApps;

        public bool TryExecutePowerAction(SystemPowerAction action, int delaySeconds, out string message, out string errorMessage)
        {
            ExecutedPowerActions.Add((action, delaySeconds));
            message = $"ok:{action}:{delaySeconds}";
            errorMessage = string.Empty;
            return true;
        }

        public bool TryLaunchApp(string queryOrTarget, out string launchedName, out string errorMessage)
        {
            launchedName = string.Empty;
            errorMessage = string.Empty;
            var match = InstalledApps.FirstOrDefault(a => a.Name.Equals(queryOrTarget, StringComparison.OrdinalIgnoreCase))
                     ?? InstalledApps.FirstOrDefault(a => a.Name.StartsWith(queryOrTarget, StringComparison.OrdinalIgnoreCase));
            if (match is null) return false;
            LaunchedApps.Add(match.Name);
            launchedName = match.Name;
            return true;
        }
    }

    private sealed class TestEnv : ICommandEnvironment, IDisposable
    {
        private readonly SettingsStore _store;
        private readonly TaskRepository _tasks;
        private readonly WallpaperAssetService _assets;

        public string CurrentDirectory { get; set; }
        public KarosSettings Settings { get; private set; }
        public IShellActions Shell => FakeShell;
        public FakeShellActions FakeShell { get; } = new();

        public TestEnv(string tempRoot)
        {
            var paths = new AppPaths(tempRoot);
            _store = new SettingsStore(paths);
            _tasks = new TaskRepository(paths);
            _assets = new WallpaperAssetService(paths);
            Settings = _store.Load();
            CurrentDirectory = tempRoot;
        }

        public void UpdateSettings(Action<KarosSettings> mutator)
        {
            mutator(Settings);
            _store.Save(Settings);
        }

        public void ResetColors()
        {
            var def = KarosSettings.CreateDefault();
            Settings.Appearance = def.Appearance;
            Settings.Terminal.BackgroundColor = def.Terminal.BackgroundColor;
            Settings.Terminal.ForegroundColor = def.Terminal.ForegroundColor;
            _store.Save(Settings);
        }

        public string ImportWallpaper(string sourcePath)
        {
            var file = _assets.ImportImage(sourcePath);
            UpdateSettings(s =>
            {
                s.Appearance.BackgroundMode = "image";
                s.Appearance.BackgroundImageFileName = file;
            });
            return file;
        }

        public IReadOnlyList<TodoTask> GetActiveTasks() => _tasks.GetActiveTasks();
        public TodoTask AddTask(string text) => _tasks.AddTask(text);
        public bool UpdateTask(long id, string newText) => _tasks.UpdateTask(id, newText);
        public bool DeleteTask(long id) => _tasks.DeleteTask(id);
        public CompletedTaskLog? CompleteTask(long id) => _tasks.CompleteTask(id);
        public IReadOnlyList<CompletedTaskLog> GetCompletedLogs(int limit = 100) => _tasks.GetCompletedLogs(limit);

        public void Dispose() => _tasks.Dispose();
    }

    [Fact]
    public void BuiltInCommands_CalAndCalcOpenCalculator()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            reg.Execute("cal", env);
            reg.Execute("CALC", env);

            Assert.Equal(2, env.FakeShell.CalculatorLaunchCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_TodoAndLogsSharePersistenceLifecycle()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            reg.Execute("todo add Ship KAROS", env);
            var active = env.GetActiveTasks();
            Assert.Single(active);

            reg.Execute($"todo done {active[0].Id}", env);
            Assert.Empty(env.GetActiveTasks());

            var logsOut = reg.Execute("logs", env);
            Assert.Contains(logsOut.Lines, l => l.Text.Contains("Ship KAROS"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_ColorsAreIndependentAndRespectCmdHex()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            reg.Execute("color desktop-bg #FFFFFF", env);
            reg.Execute("color desktop-fg auto", env);
            Assert.Equal("#FFFFFF", env.Settings.Appearance.DesktopBackground);
            Assert.Equal("auto", env.Settings.Appearance.DesktopForeground);
            Assert.Equal("#000000", env.Settings.Terminal.BackgroundColor); // independent!

            reg.Execute("color 0A", env);
            Assert.Equal("#000000", env.Settings.Terminal.BackgroundColor);
            Assert.Equal("#00FF00", env.Settings.Terminal.ForegroundColor);
            Assert.Equal("#FFFFFF", env.Settings.Appearance.DesktopBackground); // still independent!
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_RejectsArbitraryShellExecutionAndSupportsAutocomplete()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            var bad = reg.Execute("powershell -Command Get-Process", env);
            Assert.Contains(bad.Lines, l => l.Severity == CommandOutputSeverity.Error);

            var suggestions = reg.GetSuggestions("ba", env);
            Assert.Contains("background", suggestions);

            var todoSubs = reg.GetSuggestions("todo a", env);
            Assert.Contains("todo add", todoSubs);

            var aliasSuggestions = reg.GetSuggestions("bra", env);
            Assert.Contains("brave", aliasSuggestions);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_CdUpdatesWorkingDirAndOpensExplorer()
    {
        var root = CreateTempRoot();
        var target = Path.Combine(root, "Kartik", "Movies");
        Directory.CreateDirectory(target);
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            var res = reg.Execute($"cd \"{target}\"", env);
            Assert.Equal(target, env.CurrentDirectory);
            Assert.Contains(target, env.FakeShell.OpenedExplorerDirs);
            Assert.Contains(res.Lines, l => l.Severity == CommandOutputSeverity.Success);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_PromptUpdatesUserAndHostNames()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            Assert.Equal("kartik", env.Settings.Terminal.PromptUser);
            Assert.Equal("karos", env.Settings.Terminal.PromptHost);

            reg.Execute("prompt user alice", env);
            reg.Execute("config host workstation", env);
            Assert.Equal("alice", env.Settings.Terminal.PromptUser);
            Assert.Equal("workstation", env.Settings.Terminal.PromptHost);

            reg.Execute("prompt reset", env);
            Assert.Equal("kartik", env.Settings.Terminal.PromptUser);
            Assert.Equal("karos", env.Settings.Terminal.PromptHost);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_LaunchesAppsViaAliasesAndOpenAndSupportsQuitVsExit()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            reg.Execute("code", env);
            reg.Execute("ps", env);
            reg.Execute("brave", env);
            reg.Execute("open whatsapp", env);

            Assert.Equal(
                ["Visual Studio Code", "Adobe Photoshop 2022", "Brave", "WhatsApp"],
                env.FakeShell.LaunchedApps);

            reg.Execute("alias add myide Visual Studio Code", env);
            reg.Execute("myide", env);
            Assert.Equal(5, env.FakeShell.LaunchedApps.Count);

            var exitRes = reg.Execute("exit", env);
            Assert.True(exitRes.CloseTerminal);
            Assert.False(exitRes.QuitApplication);

            var quitRes = reg.Execute("quit", env);
            Assert.True(quitRes.QuitApplication);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_EasterEggsWorkWhileStayingHiddenFromHelpAndSuggestions()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            var helpOut = reg.Execute("help", env);
            Assert.DoesNotContain(helpOut.Lines, l => l.Text.Contains("xyzzy") || l.Text.Contains("iddqd"));
            Assert.DoesNotContain("xyzzy", reg.GetSuggestions(string.Empty, env));
            Assert.DoesNotContain("coffee", reg.GetSuggestions("co", env));

            Assert.Contains(reg.Execute("whoami", env).Lines, l => l.Text.Contains("kartik"));
            Assert.Contains(reg.Execute("coffee", env).Lines, l => l.Text.Contains("200 OK"));
            Assert.Contains(reg.Execute("42", env).Lines, l => l.Severity == CommandOutputSeverity.Info);
            Assert.Contains(reg.Execute("sudo rm -rf", env).Lines, l => l.Severity == CommandOutputSeverity.Warning);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_PowerCommandsDispatchCleanlyAndSupportDelayAndCancel()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            var lockRes = reg.Execute("lock", env);
            Assert.True(lockRes.CloseTerminal);
            Assert.False(lockRes.QuitApplication);

            var sleepRes = reg.Execute("sleep", env);
            Assert.True(sleepRes.CloseTerminal);
            Assert.False(sleepRes.QuitApplication);

            reg.Execute("suspend", env);

            var hibRes = reg.Execute("hibernate", env);
            Assert.True(hibRes.CloseTerminal);

            var sdNow = reg.Execute("shutdown", env);
            Assert.True(sdNow.QuitApplication);

            var sdDelay = reg.Execute("shutdown 45", env);
            Assert.False(sdDelay.QuitApplication);

            var sdCancel = reg.Execute("shutdown cancel", env);
            Assert.False(sdCancel.QuitApplication);

            var rsNow = reg.Execute("restart", env);
            Assert.True(rsNow.QuitApplication);

            var rsDelay = reg.Execute("reboot 10", env);
            Assert.False(rsDelay.QuitApplication);

            var signoutRes = reg.Execute("signout", env);
            Assert.True(signoutRes.QuitApplication);

            var badDelay = reg.Execute("shutdown -5", env);
            Assert.Contains(badDelay.Lines, l => l.Severity == CommandOutputSeverity.Warning);

            var badSleepArg = reg.Execute("sleep now", env);
            Assert.Contains(badSleepArg.Lines, l => l.Severity == CommandOutputSeverity.Warning);

            Assert.Equal(
                [
                    (SystemPowerAction.Lock, 0),
                    (SystemPowerAction.Sleep, 0),
                    (SystemPowerAction.Sleep, 0),
                    (SystemPowerAction.Hibernate, 0),
                    (SystemPowerAction.Shutdown, 0),
                    (SystemPowerAction.Shutdown, 45),
                    (SystemPowerAction.CancelShutdown, 0),
                    (SystemPowerAction.Restart, 0),
                    (SystemPowerAction.Restart, 10),
                    (SystemPowerAction.SignOut, 0)
                ],
                env.FakeShell.ExecutedPowerActions);

            Assert.Contains("shutdown cancel", reg.GetSuggestions("shutdown c", env));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void BuiltInCommands_WidgetsCommandTogglesMasterAndIndividualWidgets()
    {
        var root = CreateTempRoot();
        try
        {
            var reg = BuiltInCommands.CreateDefaultRegistry();
            using var env = new TestEnv(root);

            Assert.True(env.Settings.Widgets.ShowWidgets);
            Assert.True(env.Settings.Widgets.ShowClock);
            Assert.True(env.Settings.Widgets.ShowCalendar);
            Assert.True(env.Settings.Widgets.ShowTodo);

            reg.Execute("widgets off", env);
            Assert.False(env.Settings.Widgets.ShowWidgets);

            reg.Execute("widgets toggle", env);
            Assert.True(env.Settings.Widgets.ShowWidgets);

            reg.Execute("widgets clock off", env);
            reg.Execute("widgets calendar off", env);
            reg.Execute("widgets todo off", env);
            Assert.False(env.Settings.Widgets.ShowClock);
            Assert.False(env.Settings.Widgets.ShowCalendar);
            Assert.False(env.Settings.Widgets.ShowTodo);

            reg.Execute("widgets off", env);
            reg.Execute("widgets todo on", env);
            Assert.True(env.Settings.Widgets.ShowWidgets);
            Assert.True(env.Settings.Widgets.ShowTodo);

            var status = reg.Execute("widgets", env);
            Assert.Contains(status.Lines, l => l.Text.Contains("clock=off") && l.Text.Contains("todo=on"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string CreateTempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"karos_cmd_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
