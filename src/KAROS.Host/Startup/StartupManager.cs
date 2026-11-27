using Microsoft.Win32;
using KAROS.Host.Diagnostics;

namespace KAROS.Host.Startup;

public sealed class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KAROS";

    private readonly CrashLogger _logger;

    public StartupManager(CrashLogger logger)
    {
        _logger = logger;
    }

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                         ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null) return false;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) ||
                    string.Equals(Path.GetFileName(exePath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.Warn("Cannot register 'dotnet.exe' directly as startup entry; publish or run KAROS.exe.");
                    return false;
                }

                key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
                _logger.Info($"Enabled Windows startup entry: {exePath}");
                return true;
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                _logger.Info("Disabled Windows startup entry.");
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to update Windows startup integration.", ex);
            return false;
        }
    }
}
