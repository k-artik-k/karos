using System.Diagnostics;
using System.Reflection;
using KAROS.Core.Commands;
using Microsoft.Win32;

namespace KAROS.Host.Services;

/// <summary>
/// Safe Windows shell actions including Start Menu, App Paths, and shell:AppsFolder app resolution.
/// </summary>
public sealed class WindowsShellActions : IShellActions
{
    private readonly Lock _cacheLock = new();
    private List<InstalledAppEntry>? _cachedApps;
    private DateTimeOffset _cacheTimeUtc;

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
