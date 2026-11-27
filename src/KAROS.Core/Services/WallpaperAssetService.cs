using KAROS.Core.Settings;

namespace KAROS.Core.Services;

/// <summary>
/// Imports user-selected local image files into %LOCALAPPDATA%\KAROS\assets\wallpapers
/// so backgrounds persist across restarts and temporary source cleanup.
/// </summary>
public sealed class WallpaperAssetService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"
    };

    private readonly AppPaths _paths;

    public WallpaperAssetService(AppPaths paths)
    {
        _paths = paths;
    }

    public static bool IsSupportedImageExtension(string path)
        => SupportedExtensions.Contains(Path.GetExtension(path));

    public string ImportImage(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new ArgumentException("Image path cannot be empty.", nameof(sourcePath));
        }

        var fullSource = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullSource))
        {
            throw new FileNotFoundException($"Image file not found: {fullSource}", fullSource);
        }

        var ext = Path.GetExtension(fullSource);
        if (!SupportedExtensions.Contains(ext))
        {
            throw new InvalidOperationException($"Unsupported image format '{ext}'. Supported: png, jpg, jpeg, bmp, gif, webp.");
        }

        _paths.EnsureDirectoriesExist();

        var safeStem = SanitizeStem(Path.GetFileNameWithoutExtension(fullSource));
        var fileName = $"{safeStem}-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}{ext.ToLowerInvariant()}";
        var destination = Path.Combine(_paths.WallpapersDirectory, fileName);

        File.Copy(fullSource, destination, overwrite: true);
        return fileName;
    }

    public string? ResolveAssetPath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var cleanName = Path.GetFileName(fileName);
        var full = Path.Combine(_paths.WallpapersDirectory, cleanName);
        return File.Exists(full) ? full : null;
    }

    private static string SanitizeStem(string stem)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = stem.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray();
        var cleaned = new string(chars).Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "wallpaper" : cleaned[..Math.Min(40, cleaned.Length)];
    }
}
