using KAROS.Core.Models;

namespace KAROS.Host.Desktop;

public sealed record DesktopTopologyInfo(
    bool FoundDesktop,
    string TopologyName,
    IntPtr ProgmanHwnd,
    IntPtr DefViewHwnd,
    IntPtr ShellListViewHwnd,
    IntPtr TargetParentHwnd,
    IntPtr InsertAfterHwnd,
    bool IsProgmanDirectHost,
    string Diagnostic);

/// <summary>
/// Abstraction isolating the Windows-specific desktop wallpaper attachment logic
/// from the WebView2 renderer and application lifecycle.
/// </summary>
public interface IDesktopHostBackend
{
    DesktopTopologyInfo InspectTopology();
    DesktopHostStatus Attach(IntPtr wallpaperHwnd, Rectangle screenBounds);
    bool EnsureZOrderAndBounds(IntPtr wallpaperHwnd, Rectangle screenBounds);
    void Detach(IntPtr wallpaperHwnd);
    bool IsAttachedHierarchyHealthy(IntPtr wallpaperHwnd);
}
