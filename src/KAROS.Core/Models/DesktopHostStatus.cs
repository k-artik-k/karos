namespace KAROS.Core.Models;

public sealed record DesktopHostStatus
{
    public bool IsAttached { get; init; }
    public bool SafeMode { get; init; }
    public string Topology { get; init; } = "Unknown";
    public long ProgmanHandle { get; init; }
    public long DefViewHandle { get; init; }
    public long ShellListViewHandle { get; init; }
    public long TargetParentHandle { get; init; }
    public long WallpaperHandle { get; init; }
    public bool ZOrderVerifiedBehindIcons { get; init; }
    public int ExplorerRestartCount { get; init; }
    public DateTimeOffset? LastAttachedUtc { get; init; }
    public string DiagnosticMessage { get; init; } = string.Empty;
}
