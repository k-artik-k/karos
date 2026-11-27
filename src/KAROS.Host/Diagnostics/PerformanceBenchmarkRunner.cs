using System.Diagnostics;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Core.Tasks;
using KAROS.Host.Desktop;
using KAROS.Host.Services;
using KAROS.Host.WebView;

namespace KAROS.Host.Diagnostics;

/// <summary>
/// Measures real KAROS + embedded WebView2 resource usage across idle and suspended states
/// using an isolated temporary data directory.
/// </summary>
public static class PerformanceBenchmarkRunner
{
    public static int Run()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"karos_bench_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var paths = new AppPaths(tempRoot);
            paths.EnsureDirectoriesExist();
            var logger = new CrashLogger(paths);
            var settingsStore = new SettingsStore(paths);
            using var taskRepo = new TaskRepository(paths);
            var assetService = new WallpaperAssetService(paths);
            var desktopBackend = new WindowsDesktopBackend();
            var monitorManager = new MonitorManager();

            using var wallpaperForm = new WallpaperForm(paths, desktopBackend, monitorManager, logger, safeMode: true);
            using var controller = new KarosRuntimeController(
                paths, settingsStore, taskRepo, assetService, monitorManager, logger, wallpaperForm, inputOverlay: null);

            var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wallpaperForm.RendererReady += () => readyTcs.TrySetResult();

            int exitCode = 0;
            wallpaperForm.Shown += async (_, _) =>
            {
                try
                {
                    await Task.WhenAny(readyTcs.Task, Task.Delay(12000));
                    await Task.Delay(1500);

                    var idle = await MeasureWindowAsync("Idle (Static)", TimeSpan.FromSeconds(3));

                    wallpaperForm.SetSuspended(true, "BenchmarkLock");
                    await Task.Delay(1500);
                    var suspended = await MeasureWindowAsync("Suspended", TimeSpan.FromSeconds(3));

                    var sw = Stopwatch.StartNew();
                    wallpaperForm.SetSuspended(false, "BenchmarkResume");
                    await Task.Yield();
                    controller.PushFullStateToRenderer();
                    sw.Stop();

                    Console.WriteLine("=== KAROS Real Performance Benchmark ===");
                    Console.WriteLine($"CPU Logical Cores: {Environment.ProcessorCount}");
                    PrintSample(idle);
                    PrintSample(suspended);
                    Console.WriteLine($"Resume Latency (host + WebView2 resume trigger): {sw.Elapsed.TotalMilliseconds:0.00} ms");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Benchmark failed: {ex}");
                    exitCode = 1;
                }
                finally
                {
                    wallpaperForm.Close();
                }
            };

            Application.Run(wallpaperForm);
            return exitCode;
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private sealed record BenchmarkSample(string Phase, double HostMb, double WebViewMb, double TotalMb, double CpuPercent, int WebViewProcessCount);

    private static async Task<BenchmarkSample> MeasureWindowAsync(string phase, TimeSpan window)
    {
        var self = Process.GetCurrentProcess();
        var startPids = GetDescendantProcesses(self.Id);
        var startCpu = SumCpuTime(self, startPids);
        var sw = Stopwatch.StartNew();

        await Task.Delay(window);

        sw.Stop();
        self.Refresh();
        var endPids = GetDescendantProcesses(self.Id);
        var endCpu = SumCpuTime(self, endPids);

        double cpuMs = Math.Max(0, (endCpu - startCpu).TotalMilliseconds);
        double cpuPct = (cpuMs / (sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount)) * 100.0;

        double hostMb = self.WorkingSet64 / (1024.0 * 1024.0);
        double webViewMb = endPids.Sum(p =>
        {
            try { p.Refresh(); return p.WorkingSet64 / (1024.0 * 1024.0); }
            catch { return 0; }
        });

        int count = endPids.Count;
        foreach (var p in startPids) p.Dispose();
        foreach (var p in endPids) p.Dispose();

        return new BenchmarkSample(phase, hostMb, webViewMb, hostMb + webViewMb, cpuPct, count);
    }

    private static void PrintSample(BenchmarkSample s)
    {
        Console.WriteLine(
            $"{s.Phase,-22} | Total RAM: {s.TotalMb,6:0.0} MB (Host: {s.HostMb,5:0.0} MB, WebView2[{s.WebViewProcessCount}]: {s.WebViewMb,5:0.0} MB) | CPU: {s.CpuPercent,5:0.00}%");
    }

    private static TimeSpan SumCpuTime(Process self, List<Process> children)
    {
        TimeSpan total = self.TotalProcessorTime;
        foreach (var c in children)
        {
            try { c.Refresh(); total += c.TotalProcessorTime; } catch { }
        }
        return total;
    }

    private static List<Process> GetDescendantProcesses(int rootPid)
    {
        var result = new List<Process>();
        try
        {
            var all = Process.GetProcessesByName("msedgewebview2");
            var parentMap = BuildParentPidMap();
            var relevant = new HashSet<int> { rootPid };

            bool added;
            do
            {
                added = false;
                foreach (var kvp in parentMap)
                {
                    if (!relevant.Contains(kvp.Key) && relevant.Contains(kvp.Value))
                    {
                        relevant.Add(kvp.Key);
                        added = true;
                    }
                }
            } while (added);

            foreach (var p in all)
            {
                if (relevant.Contains(p.Id)) result.Add(p);
                else p.Dispose();
            }
        }
        catch { }
        return result;
    }

    private static Dictionary<int, int> BuildParentPidMap()
    {
        var map = new Dictionary<int, int>();
        IntPtr snap = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    map[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                }
                while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return map;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto, SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto, SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
