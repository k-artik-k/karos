namespace KAROS.Core.Settings;

/// <summary>
/// Resolves all local-first KAROS storage paths under %LOCALAPPDATA%\KAROS.
/// </summary>
public sealed class AppPaths
{
    public string RootDirectory { get; }
    public string ConfigDirectory => Path.Combine(RootDirectory, "config");
    public string SettingsFilePath => Path.Combine(ConfigDirectory, "settings.json");
    public string SettingsBackupPath => Path.Combine(ConfigDirectory, "settings.json.bak");
    public string TaskbarStatePath => Path.Combine(ConfigDirectory, "taskbar_state.json");
    public string DataDirectory => Path.Combine(RootDirectory, "data");
    public string DatabasePath => Path.Combine(DataDirectory, "karos.db");
    public string AssetsDirectory => Path.Combine(RootDirectory, "assets");
    public string WallpapersDirectory => Path.Combine(AssetsDirectory, "wallpapers");
    public string LogsDirectory => Path.Combine(RootDirectory, "logs");
    public string WebViewDataDirectory => Path.Combine(RootDirectory, "webview");

    public AppPaths(string? rootDirectory = null)
    {
        var envOverride = Environment.GetEnvironmentVariable("KAROS_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            RootDirectory = Path.GetFullPath(rootDirectory);
        }
        else if (!string.IsNullOrWhiteSpace(envOverride))
        {
            RootDirectory = Path.GetFullPath(envOverride);
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDirectory = Path.Combine(localAppData, "KAROS");
        }
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(AssetsDirectory);
        Directory.CreateDirectory(WallpapersDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(WebViewDataDirectory);
    }
}
