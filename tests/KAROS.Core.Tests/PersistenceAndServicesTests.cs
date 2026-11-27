using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Core.Tasks;

namespace KAROS.Core.Tests;

public class PersistenceAndServicesTests
{
    [Fact]
    public void ColorService_AutoContrastPicksReadableText()
    {
        Assert.Equal("#000000", ColorService.GetAutoContrastForeground("#FFFFFF"));
        Assert.Equal("#FFFFFF", ColorService.GetAutoContrastForeground("#0000AA"));
        Assert.Equal("#FFFFFF", ColorService.GetAutoContrastForeground("#000000"));
        Assert.Equal("#000000", ColorService.GetAutoContrastForeground("#FFFF00"));
    }

    [Fact]
    public void ColorService_ParsesAndValidatesCmdHex()
    {
        Assert.True(ColorService.TryParseCmdColorCode("0A", out var bg, out var fg));
        Assert.Equal("#000000", bg);
        Assert.Equal("#00FF00", fg);
        Assert.False(ColorService.TryParseCmdColorCode("00", out _, out _));
    }

    [Fact]
    public void SettingsStore_RecoversFromCorruptedPrimaryUsingBackup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"karos_cfg_test_{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(root);
            var store = new SettingsStore(paths);
            var settings = store.Load();
            settings.Appearance.DesktopBackground = "#112233";
            store.Save(settings);

            // Second save creates .bak with #112233 before corrupting primary
            settings.Appearance.DesktopBackground = "#445566";
            store.Save(settings);

            File.WriteAllText(paths.SettingsFilePath, "{ broken json !!!");
            var recovered = store.Load();
            Assert.Equal("#112233", recovered.Appearance.DesktopBackground);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void TaskRepository_PersistsAcrossInstancesAndArchivesCompletedTasks()
    {
        var root = Path.Combine(Path.GetTempPath(), $"karos_db_test_{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(root);
            using (var repo1 = new TaskRepository(paths))
            {
                var added = repo1.AddTask("Verify SQLite persistence");
                Assert.True(repo1.UpdateTask(added.Id, "Verify SQLite persistence updated"));
            }

            using (var repo2 = new TaskRepository(paths))
            {
                var list = repo2.GetActiveTasks();
                Assert.Single(list);
                Assert.Equal("Verify SQLite persistence updated", list[0].Text);

                var log = repo2.CompleteTask(list[0].Id);
                Assert.NotNull(log);
                Assert.Empty(repo2.GetActiveTasks());
                var logs = repo2.GetCompletedLogs();
                Assert.Single(logs);
                Assert.Equal("Verify SQLite persistence updated", logs[0].Text);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WallpaperAssetService_CopiesImageLocallySurvivingSourceDeletion()
    {
        var root = Path.Combine(Path.GetTempPath(), $"karos_asset_test_{Guid.NewGuid():N}");
        var srcFile = Path.Combine(Path.GetTempPath(), $"source_bg_{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(srcFile, [137, 80, 78, 71, 13, 10, 26, 10]);
            var paths = new AppPaths(root);
            var svc = new WallpaperAssetService(paths);

            var fileName = svc.ImportImage(srcFile);
            File.Delete(srcFile);

            var resolved = svc.ResolveAssetPath(fileName);
            Assert.NotNull(resolved);
            Assert.True(File.Exists(resolved));
        }
        finally
        {
            if (File.Exists(srcFile)) File.Delete(srcFile);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void IpcValidator_AllowsValidActionsAndBlocksArbitraryExecution()
    {
        Assert.True(IpcValidator.TryParse("""{"action":"todoAdd","payload":{"text":"hi"}}""", out var msg, out _));
        Assert.Equal("todoAdd", msg!.Action);

        Assert.False(IpcValidator.TryParse("""{"action":"execPowerShell","payload":{}}""", out _, out var err));
        Assert.Contains("not allowlisted", err);
    }
}
