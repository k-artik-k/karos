using KAROS.Core.Commands;
using KAROS.Core.Models;

namespace KAROS.Host.Services;

public sealed class RuntimeCommandEnvironment : ICommandEnvironment
{
    private readonly KarosRuntimeController _controller;

    public string CurrentDirectory { get; set; }
    public KarosSettings Settings => _controller.Settings;
    public IShellActions Shell { get; }

    public RuntimeCommandEnvironment(KarosRuntimeController controller, IShellActions shell)
    {
        _controller = controller;
        Shell = shell;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        CurrentDirectory = Directory.Exists(home) ? home : "C:\\";
    }

    public void UpdateSettings(Action<KarosSettings> mutator) => _controller.UpdateSettings(mutator);
    public void ResetColors() => _controller.ResetColorsToDefaults();
    public string ImportWallpaper(string sourcePath) => _controller.ImportWallpaperImage(sourcePath);
    public IReadOnlyList<TodoTask> GetActiveTasks() => _controller.GetActiveTasks();
    public TodoTask AddTask(string text) => _controller.AddTask(text);
    public bool UpdateTask(long id, string newText) => _controller.UpdateTask(id, newText);
    public bool DeleteTask(long id) => _controller.DeleteTask(id);
    public CompletedTaskLog? CompleteTask(long id) => _controller.CompleteTask(id);
    public IReadOnlyList<CompletedTaskLog> GetCompletedLogs(int limit = 100) => _controller.GetCompletedLogs(limit);
}
