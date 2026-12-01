using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using KAROS.Core.Commands;
using KAROS.Host.Win32;
using Microsoft.Win32;

namespace KAROS.Host.Services;

/// <summary>
/// Safe Windows shell actions including Start Menu, App Paths, shell:AppsFolder app resolution,
/// and explicit workstation power/session commands.
/// </summary>
public sealed class WindowsShellActions : IShellActions
{
    private readonly Lock _cacheLock = new();
    private readonly Action? _beforeSystemExit;
    private List<InstalledAppEntry>? _cachedApps;
    private DateTimeOffset _cacheTimeUtc;

    public WindowsShellActions(Action? beforeSystemExit = null)
    {
        _beforeSystemExit = beforeSystemExit;
    }

    public void OpenFolderInExplorer(string directoryPath)
    {
        if (!Directory.Exists(directoryPath)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{directoryPath}\"",
            UseShellExecute = true
        });
    }

    public void OpenFileOrFolder(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }

    public void OpenCalculator()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "calc.exe",
            UseShellExecute = true
        });
    }

    public bool TryExecutePowerAction(SystemPowerAction action, int delaySeconds, out string message, out string errorMessage)
    {
        message = string.Empty;
        errorMessage = string.Empty;

        try
        {
            switch (action)
            {
                case SystemPowerAction.Lock:
                    ScheduleUiAction(() =>
                    {
                        if (!NativeMethods.LockWorkStation())
                        {
                            Trace.WriteLine($"LockWorkStation failed: {Marshal.GetLastWin32Error()}");
                        }
                    });
                    message = "locking workstation...";
                    return true;

                case SystemPowerAction.Sleep:
                    if (!NativeMethods.IsPwrSuspendAllowed())
                    {
                        errorMessage = "sleep is not supported or is disabled on this PC";
                        return false;
                    }
                    ScheduleUiAction(() => Application.SetSuspendState(PowerState.Suspend, force: false, disableWakeEvent: false));
                    message = "putting PC to sleep...";
                    return true;

                case SystemPowerAction.Hibernate:
                    if (!NativeMethods.IsPwrHibernateAllowed())
                    {
                        errorMessage = "hibernation is not enabled on this PC";
                        return false;
                    }
                    ScheduleUiAction(() => Application.SetSuspendState(PowerState.Hibernate, force: false, disableWakeEvent: false));
                    message = "hibernating PC...";
                    return true;

                case SystemPowerAction.Shutdown:
                    return RunShutdownUtility(
                        $"/s /t {delaySeconds}",
                        restoreBeforeRun: delaySeconds == 0,
                        successMessage: delaySeconds == 0
                            ? "shutting down Windows..."
                            : $"shutting down in {delaySeconds}s (run 'shutdown cancel' to abort)",
                        out message,
                        out errorMessage);

                case SystemPowerAction.Restart:
                    return RunShutdownUtility(
                        $"/r /t {delaySeconds}",
                        restoreBeforeRun: delaySeconds == 0,
                        successMessage: delaySeconds == 0
                            ? "restarting Windows..."
                            : $"restarting in {delaySeconds}s (run 'restart cancel' to abort)",
                        out message,
                        out errorMessage);

                case SystemPowerAction.SignOut:
                    return RunShutdownUtility(
                        "/l",
                        restoreBeforeRun: true,
                        successMessage: "signing out of Windows...",
                        out message,
                        out errorMessage);

                case SystemPowerAction.CancelShutdown:
                    return RunShutdownUtility(
                        "/a",
                        restoreBeforeRun: false,
                        successMessage: "scheduled shutdown/restart cancelled",
                        out message,
                        out errorMessage);

                default:
                    errorMessage = $"unsupported power action '{action}'";
                    return false;
            }
        }
        catch (Exception ex)
        {
            errorMessage = $"power command failed: {ex.Message}";
            return false;
        }
    }

    private bool RunShutdownUtility(
        string arguments,
        bool restoreBeforeRun,
        string successMessage,
        out string message,
        out string errorMessage)
    {
        message = string.Empty;
        errorMessage = string.Empty;

        if (restoreBeforeRun)
        {
            _beforeSystemExit?.Invoke();
        }

        var exePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = File.Exists(exePath) ? exePath : "shutdown.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });

        if (proc is null)
        {
            errorMessage = "could not start shutdown.exe";
            return false;
        }

        proc.WaitForExit(3000);
        if (!proc.HasExited || proc.ExitCode == 0)
        {
            message = successMessage;
            return true;
        }

        var detail = proc.StandardError.ReadToEnd().Trim();
        if (string.IsNullOrEmpty(detail))
        {
            detail = proc.StandardOutput.ReadToEnd().Trim();
        }
        errorMessage = proc.ExitCode == 1116
            ? "no scheduled shutdown or restart to cancel"
            : string.IsNullOrEmpty(detail) ? $"shutdown.exe exited with code {proc.ExitCode}" : detail;
        return false;
    }

    private static void ScheduleUiAction(Action callback)
    {
        if (SynchronizationContext.Current is null)
        {
            callback();
            return;
        }

        var timer = new System.Windows.Forms.Timer { Interval = 120 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            callback();
        };
        timer.Start();
    }

    public IReadOnlyList<InstalledAppEntry> GetInstalledApps()
    {
        lock (_cacheLock)
        {
            if (_cachedApps is not null && (DateTimeOffset.UtcNow - _cacheTimeUtc).TotalSeconds < 60)
            {
                return _cachedApps;
            }

            var list = new List<InstalledAppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Enumerate shell:AppsFolder (covers Store/UWP apps like WhatsApp + desktop apps)
            foreach (var entry in EnumerateShellAppsFolder())
            {
                if (seen.Add(entry.Name))
                {
                    list.Add(entry);
                }
            }

            // 2. Enumerate Start Menu .lnk shortcuts
            foreach (var root in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
            })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        var name = Path.GetFileNameWithoutExtension(lnk);
                        if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                        {
                            list.Add(new InstalledAppEntry(name, lnk));
                        }
                    }
                }
                catch
                {
                    // Skip unreadable Start Menu folders
                }
            }

            // 3. Enumerate HKLM / HKCU App Paths
            CollectAppPaths(Registry.CurrentUser, list, seen);
            CollectAppPaths(Registry.LocalMachine, list, seen);

            _cachedApps = list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _cacheTimeUtc = DateTimeOffset.UtcNow;
            return _cachedApps;
        }
    }

    public bool TryLaunchApp(string queryOrTarget, out string launchedName, out string errorMessage)
    {
        launchedName = string.Empty;
        errorMessage = string.Empty;

        var query = (queryOrTarget ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(query)) return false;

        if (File.Exists(query))
        {
            OpenFileOrFolder(query);
            launchedName = Path.GetFileNameWithoutExtension(query);
            return true;
        }

        // Check known simple system executables directly (e.g. explorer.exe, notepad.exe, mspaint.exe)
        if (query.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !query.Contains(' '))
        {
            var resolvedExe = ResolveExeInAppPathsOrSystem(query);
            if (resolvedExe is not null)
            {
                Process.Start(new ProcessStartInfo { FileName = resolvedExe, UseShellExecute = true });
                launchedName = Path.GetFileNameWithoutExtension(resolvedExe);
                return true;
            }
        }

        var apps = GetInstalledApps();

        // 1. Exact name match
        var match = apps.FirstOrDefault(a => string.Equals(a.Name, query, StringComparison.OrdinalIgnoreCase));

        // 2. Prefix match (prefer highest/newest version e.g. Adobe Photoshop 2022 over CS2)
        match ??= apps
            .Where(a => a.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        // 3. Contains match
        match ??= apps
            .Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Name.Length)
            .FirstOrDefault();

        if (match is null)
        {
            return false;
        }

        try
        {
            LaunchEntry(match);
            launchedName = match.Name;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"failed to launch {match.Name}: {ex.Message}";
            return false;
        }
    }

    private static void LaunchEntry(InstalledAppEntry entry)
    {
        if (File.Exists(entry.LaunchTarget))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = entry.LaunchTarget,
                UseShellExecute = true
            });
            return;
        }

        // shell:AppsFolder AppID (works for Store UWP apps like WhatsApp as well as AUMID desktop apps)
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"shell:AppsFolder\\{entry.LaunchTarget}",
            UseShellExecute = true
        });
    }

    private static string? ResolveExeInAppPathsOrSystem(string exeName)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
                if (key?.GetValue(null) is string val)
                {
                    var clean = val.Trim('"');
                    if (File.Exists(clean)) return clean;
                }
            }
            catch { }
        }

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exeName);
        if (File.Exists(sys32)) return sys32;
        var winExe = Path.Combine(winDir, exeName);
        return File.Exists(winExe) ? winExe : null;
    }

    private static void CollectAppPaths(RegistryKey hive, List<InstalledAppEntry> list, HashSet<string> seen)
    {
        try
        {
            using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
            if (key is null) return;
            foreach (var subName in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(subName);
                if (sub?.GetValue(null) is not string rawPath) continue;
                var cleanPath = rawPath.Trim('"');
                if (!File.Exists(cleanPath)) continue;
                var baseName = Path.GetFileNameWithoutExtension(subName);
                if (!string.IsNullOrWhiteSpace(baseName) && seen.Add(baseName))
                {
                    list.Add(new InstalledAppEntry(baseName, cleanPath));
                }
            }
        }
        catch { }
    }

    private static List<InstalledAppEntry> EnumerateShellAppsFolder()
    {
        var results = new List<InstalledAppEntry>();
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return results;
            object? shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null) return results;

            object? folder = shellType.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shellObj, ["shell:AppsFolder"]);
            if (folder is null) return results;

            object? items = folder.GetType().InvokeMember("Items", BindingFlags.InvokeMethod, null, folder, null);
            if (items is System.Collections.IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (item is null) continue;
                    var itemType = item.GetType();
                    var name = itemType.InvokeMember("Name", BindingFlags.GetProperty, null, item, null) as string;
                    var path = itemType.InvokeMember("Path", BindingFlags.GetProperty, null, item, null) as string;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
                    {
                        results.Add(new InstalledAppEntry(name.Trim(), path.Trim()));
                    }
                }
            }
        }
        catch
        {
            // Fall back cleanly to Start Menu & App Paths
        }
        return results;
    }
}
