using KAROS.Core.Filesystem;

namespace KAROS.Core.Tests;

public class SmartPathResolverTests
{
    [Fact]
    public void ResolveDirectory_ResolvesSpaceSeparatedDriveAndSegmentsCaseInsensitively()
    {
        var tree = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [@"D:\"] = [@"D:\Kartik", @"D:\Other"],
            [@"D:\Kartik"] = [@"D:\Kartik\Movies", @"D:\Kartik\Music"]
        };

        var result = SmartPathResolver.ResolveDirectory(
            @"C:\Users\pkart",
            ["d", "kartik", "movies"],
            drive => drive == @"D:\",
            dir => tree.TryGetValue(dir, out var children) ? children : []);

        Assert.Equal(PathResolutionStatus.Success, result.Status);
        Assert.Equal(@"D:\Kartik\Movies", result.ResolvedPath);
    }

    [Fact]
    public void ResolveDirectory_DetectsAmbiguousCaseVariantsWithoutSilentlyChoosing()
    {
        var tree = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [@"D:\"] = [@"D:\Kartik"],
            [@"D:\Kartik"] = [@"D:\Kartik\Movies", @"D:\Kartik\movies"]
        };

        var result = SmartPathResolver.ResolveDirectory(
            @"C:\",
            ["d", "kartik", "movies"],
            drive => drive == @"D:\",
            dir => tree.TryGetValue(dir, out var children) ? children : []);

        Assert.Equal(PathResolutionStatus.Ambiguous, result.Status);
        Assert.Equal(2, result.AmbiguousMatches.Count);
        Assert.Contains("Ambiguous match", result.ErrorMessage);
    }

    [Fact]
    public void ResolveDirectory_ReportsMissingDriveAndMissingSegment()
    {
        var missingDrive = SmartPathResolver.ResolveDirectory(
            @"C:\",
            ["z", "folder"],
            _ => false,
            _ => []);
        Assert.Equal(PathResolutionStatus.MissingDrive, missingDrive.Status);

        var missingFolder = SmartPathResolver.ResolveDirectory(
            @"C:\",
            ["d", "missing"],
            drive => drive == @"D:\",
            _ => []);
        Assert.Equal(PathResolutionStatus.NotFound, missingFolder.Status);
    }

    [Fact]
    public void ResolveDirectory_SupportsRealFilesystemDotAndDotDotAndQuotedSpaces()
    {
        var root = Path.Combine(Path.GetTempPath(), $"karos_path_test_{Guid.NewGuid():N}");
        var sub = Path.Combine(root, "My Projects");
        Directory.CreateDirectory(sub);

        try
        {
            var toSub = SmartPathResolver.ResolveDirectory(root, ["my projects"]);
            Assert.Equal(PathResolutionStatus.Success, toSub.Status);
            Assert.Equal(sub, toSub.ResolvedPath);

            var dot = SmartPathResolver.ResolveDirectory(sub, ["."]);
            Assert.Equal(sub, dot.ResolvedPath);

            var dotDot = SmartPathResolver.ResolveDirectory(sub, [".."]);
            Assert.Equal(root, dotDot.ResolvedPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
