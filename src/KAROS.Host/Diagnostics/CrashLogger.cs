using KAROS.Core.Settings;

namespace KAROS.Host.Diagnostics;

public sealed class CrashLogger
{
    private readonly AppPaths _paths;
    private readonly Lock _sync = new();

    public CrashLogger(AppPaths paths)
    {
        _paths = paths;
    }

    public string LogFilePath => Path.Combine(_paths.LogsDirectory, $"karos-{DateTime.Now:yyyyMMdd}.log");

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message}{Environment.NewLine}{ex}";
        Write("ERROR", full);
    }

    private void Write(string level, string message)
    {
        try
        {
            lock (_sync)
            {
                _paths.EnsureDirectoriesExist();
                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch
        {
            // Logging must never crash the host
        }
    }
}
