namespace KAROS.Core.Filesystem;

public enum PathResolutionStatus
{
    Success,
    MissingDrive,
    NotFound,
    Ambiguous,
    InvalidPath
}

public sealed record PathResolutionResult(
    PathResolutionStatus Status,
    string ResolvedPath,
    string ErrorMessage,
    IReadOnlyList<string> AmbiguousMatches);

/// <summary>
/// Resolves both conventional Windows paths (D:\Kartik\Movies, "D:\My Projects", .., .)
/// and shorthand space-separated paths (e.g. "d kartik movies" -> "D:\Kartik\Movies")
/// using explicit case-insensitive directory enumeration and ambiguity detection.
/// </summary>
public static class SmartPathResolver
{
    public static PathResolutionResult ResolveDirectory(
        string currentDirectory,
        IReadOnlyList<string> args,
        Func<string, bool>? driveExistsOverride = null,
        Func<string, IEnumerable<string>>? enumerateDirsOverride = null)
    {
        if (args.Count == 0)
        {
            return new PathResolutionResult(PathResolutionStatus.Success, currentDirectory, string.Empty, []);
        }

        var driveExists = driveExistsOverride ?? Directory.Exists;
        var enumDirs = enumerateDirsOverride ?? (dir => Directory.EnumerateDirectories(dir));

        // 1. Check shorthand drive syntax: "d kartik movies" or "d:" or "d"
        if (TryParseDriveToken(args[0], out char driveLetter) &&
            (args.Count > 1 || !args[0].Contains('\\') && !args[0].Contains('/')))
        {
            // Distinguish "cd d" when "d" is a folder inside currentDirectory vs a drive shorthand when followed by path tokens
            string driveRoot = $"{char.ToUpperInvariant(driveLetter)}:\\";
            if (args.Count > 1 || args[0].EndsWith(':'))
            {
                if (!driveExists(driveRoot))
                {
                    return new PathResolutionResult(
                        PathResolutionStatus.MissingDrive,
                        string.Empty,
                        $"Drive {driveRoot} was not found or is not ready.",
                        []);
                }

                return ResolveSegmentsStepByStep(driveRoot, args.Skip(1).ToArray(), enumDirs);
            }
        }

        // 2. Single conventional argument (e.g. "D:\Kartik\Movies", "..", ".", "subdir", "D:/Kartik")
        if (args.Count == 1)
        {
            var raw = args[0].Trim();
            if (string.IsNullOrEmpty(raw))
            {
                return new PathResolutionResult(PathResolutionStatus.Success, currentDirectory, string.Empty, []);
            }

            if (raw == ".")
            {
                return new PathResolutionResult(PathResolutionStatus.Success, currentDirectory, string.Empty, []);
            }

            if (raw == "..")
            {
                var parent = Directory.GetParent(currentDirectory)?.FullName ?? currentDirectory;
                return new PathResolutionResult(PathResolutionStatus.Success, parent, string.Empty, []);
            }

            if (raw == "\\" || raw == "/")
            {
                var root = Path.GetPathRoot(currentDirectory) ?? "C:\\";
                return new PathResolutionResult(PathResolutionStatus.Success, root, string.Empty, []);
            }

            if (Path.IsPathRooted(raw))
            {
                var root = Path.GetPathRoot(raw);
                if (string.IsNullOrWhiteSpace(root) || !driveExists(root))
                {
                    return new PathResolutionResult(
                        PathResolutionStatus.MissingDrive,
                        string.Empty,
                        $"Drive or root '{root}' was not found.",
                        []);
                }

                var rel = raw[root.Length..];
                var segs = SplitPathSegments(rel);
                return ResolveSegmentsStepByStep(NormalizeDriveRoot(root), segs, enumDirs);
            }

            // Relative path (could contain slashes or be a single folder or drive letter)
            var relSegs = SplitPathSegments(raw);
            var relResult = ResolveSegmentsStepByStep(currentDirectory, relSegs, enumDirs);
            if (relResult.Status == PathResolutionStatus.Success || relResult.Status == PathResolutionStatus.Ambiguous)
            {
                return relResult;
            }

            // If a single letter like "cd d" wasn't a folder in CWD, treat as drive D:\ if it exists
            if (relSegs.Length == 1 && TryParseDriveToken(relSegs[0], out char singleDrive))
            {
                string dRoot = $"{char.ToUpperInvariant(singleDrive)}:\\";
                if (driveExists(dRoot))
                {
                    return new PathResolutionResult(PathResolutionStatus.Success, dRoot, string.Empty, []);
                }
            }

            return relResult;
        }

        // 3. Multiple relative tokens (e.g. "cd kartik movies" from C:\ or CWD)
        return ResolveSegmentsStepByStep(currentDirectory, args, enumDirs);
    }

    public static PathResolutionResult ResolveTargetPath(
        string currentDirectory,
        string rawPath,
        Func<string, bool>? driveExistsOverride = null,
        Func<string, IEnumerable<string>>? enumerateEntriesOverride = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return new PathResolutionResult(PathResolutionStatus.InvalidPath, string.Empty, "Path cannot be empty.", []);
        }

        var trimmed = rawPath.Trim();
        var driveExists = driveExistsOverride ?? Directory.Exists;
        var enumEntries = enumerateEntriesOverride ?? (dir => Directory.EnumerateFileSystemEntries(dir));

        string baseDir;
        string[] segments;

        if (Path.IsPathRooted(trimmed))
        {
            var root = Path.GetPathRoot(trimmed);
            if (string.IsNullOrWhiteSpace(root) || !driveExists(root))
            {
                return new PathResolutionResult(PathResolutionStatus.MissingDrive, string.Empty, $"Drive '{root}' not found.", []);
            }
            baseDir = NormalizeDriveRoot(root);
            segments = SplitPathSegments(trimmed[root.Length..]);
        }
        else
        {
            baseDir = currentDirectory;
            segments = SplitPathSegments(trimmed);
        }

        return ResolveSegmentsStepByStep(baseDir, segments, enumEntries, allowFilesOnLastSegment: true);
    }

    private static PathResolutionResult ResolveSegmentsStepByStep(
        string startDir,
        IReadOnlyList<string> segments,
        Func<string, IEnumerable<string>> enumerateChildren,
        bool allowFilesOnLastSegment = false)
    {
        string current = startDir;

        for (int i = 0; i < segments.Count; i++)
        {
            var seg = segments[i].Trim();
            if (string.IsNullOrEmpty(seg) || seg == ".")
            {
                continue;
            }

            if (seg == "..")
            {
                current = Directory.GetParent(current)?.FullName ?? current;
                continue;
            }

            bool isLast = i == segments.Count - 1;
            IEnumerable<string> children;
            try
            {
                children = enumerateChildren(current);
            }
            catch (Exception ex)
            {
                return new PathResolutionResult(
                    PathResolutionStatus.NotFound,
                    string.Empty,
                    $"Cannot access '{current}': {ex.Message}",
                    []);
            }

            var matches = new List<string>();
            foreach (var childPath in children)
            {
                var name = Path.GetFileName(childPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(name, seg, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(childPath);
                }
            }

            if (matches.Count == 0)
            {
                var kind = allowFilesOnLastSegment && isLast ? "Entry" : "Directory";
                return new PathResolutionResult(
                    PathResolutionStatus.NotFound,
                    string.Empty,
                    $"{kind} '{seg}' not found inside '{current}'.",
                    []);
            }

            if (matches.Count > 1)
            {
                return new PathResolutionResult(
                    PathResolutionStatus.Ambiguous,
                    string.Empty,
                    $"Ambiguous match for '{seg}' inside '{current}': {string.Join(", ", matches.Select(Path.GetFileName))}",
                    matches);
            }

            current = matches[0];
        }

        return new PathResolutionResult(PathResolutionStatus.Success, current, string.Empty, []);
    }

    private static bool TryParseDriveToken(string token, out char driveLetter)
    {
        driveLetter = '\0';
        var t = token.Trim();
        if (t.Length == 1 && char.IsAsciiLetter(t[0]))
        {
            driveLetter = t[0];
            return true;
        }
        if (t.Length == 2 && char.IsAsciiLetter(t[0]) && t[1] == ':')
        {
            driveLetter = t[0];
            return true;
        }
        return false;
    }

    private static string[] SplitPathSegments(string path)
        => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    private static string NormalizeDriveRoot(string root)
        => root.Length == 2 && root[1] == ':' ? $"{char.ToUpperInvariant(root[0])}:\\" : root;
}
