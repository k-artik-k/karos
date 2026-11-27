using System.Text.Json;
using KAROS.Core.Models;

namespace KAROS.Core.Settings;

/// <summary>
/// Atomic local JSON settings persistence with automatic backup recovery.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly AppPaths _paths;
    private readonly Lock _sync = new();

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
    }

    public KarosSettings Load()
    {
        lock (_sync)
        {
            _paths.EnsureDirectoriesExist();

            if (TryReadSettings(_paths.SettingsFilePath, out var primary))
            {
                return Normalize(primary);
            }

            if (TryReadSettings(_paths.SettingsBackupPath, out var backup))
            {
                SaveInternal(backup);
                return Normalize(backup);
            }

            var defaults = KarosSettings.CreateDefault();
            SaveInternal(defaults);
            return defaults;
        }
    }

    public void Save(KarosSettings settings)
    {
        lock (_sync)
        {
            _paths.EnsureDirectoriesExist();
            SaveInternal(Normalize(settings));
        }
    }

    public KarosSettings ResetToDefaults()
    {
        var defaults = KarosSettings.CreateDefault();
        Save(defaults);
        return defaults;
    }

    private void SaveInternal(KarosSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var tempPath = _paths.SettingsFilePath + ".tmp";
        File.WriteAllText(tempPath, json);

        if (File.Exists(_paths.SettingsFilePath))
        {
            File.Replace(tempPath, _paths.SettingsFilePath, _paths.SettingsBackupPath, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tempPath, _paths.SettingsFilePath);
            File.Copy(_paths.SettingsFilePath, _paths.SettingsBackupPath, overwrite: true);
        }
    }

    private static bool TryReadSettings(string path, out KarosSettings settings)
    {
        settings = new KarosSettings();
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            var parsed = JsonSerializer.Deserialize<KarosSettings>(json, JsonOptions);
            if (parsed is null)
            {
                return false;
            }

            settings = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static KarosSettings Normalize(KarosSettings s)
    {
        s.Appearance ??= new AppearanceSettings();
        s.Widgets ??= new WidgetSettings();
        s.Terminal ??= new TerminalSettings();
        if (string.IsNullOrWhiteSpace(s.Terminal.PromptUser)) s.Terminal.PromptUser = "kartik";
        if (string.IsNullOrWhiteSpace(s.Terminal.PromptHost)) s.Terminal.PromptHost = "karos";
        s.Terminal.CommandHistory ??= [];
        if (s.Terminal.CommandHistory.Count > 250)
        {
            s.Terminal.CommandHistory = s.Terminal.CommandHistory.TakeLast(250).ToList();
        }
        s.Performance ??= new PerformanceSettings();
        s.Windows ??= new WindowsIntegrationSettings();

        if (s.AppAliases is null || s.AppAliases.Count == 0)
        {
            s.AppAliases = KarosSettings.CreateDefaultAppAliases();
        }
        else
        {
            s.AppAliases = new Dictionary<string, string>(s.AppAliases, StringComparer.OrdinalIgnoreCase);
            if (s.SchemaVersion < 4)
            {
                foreach (var kv in KarosSettings.CreateDefaultAppAliases())
                {
                    s.AppAliases.TryAdd(kv.Key, kv.Value);
                }
            }
        }

        // Migrate untouched v1 default palette to crisp Windows 7 retro widget palette
        if (s.SchemaVersion < 2)
        {
            if (s.Appearance.PanelBackground.Equals("#000080", StringComparison.OrdinalIgnoreCase))
            {
                s.Appearance.PanelBackground = "#F2F5F9";
            }
            if (s.Appearance.BorderColor.Equals("#B8B8C8", StringComparison.OrdinalIgnoreCase))
            {
                s.Appearance.BorderColor = "#7A96B8";
            }
            if (s.Terminal.TitleBarBackground.Equals("#D4D0C8", StringComparison.OrdinalIgnoreCase))
            {
                s.Terminal.TitleBarBackground = "#D0DFEE";
                s.Terminal.TitleBarForeground = "#111827";
                s.Terminal.BorderColor = "#4D6C8F";
            }
        }
        s.SchemaVersion = 4;
        return s;
    }
}
