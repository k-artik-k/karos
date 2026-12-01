namespace KAROS.Core.Models;

public sealed class KarosSettings
{
    public int SchemaVersion { get; set; } = 4;
    public AppearanceSettings Appearance { get; set; } = new();
    public WidgetSettings Widgets { get; set; } = new();
    public TerminalSettings Terminal { get; set; } = new();
    public PerformanceSettings Performance { get; set; } = new();
    public WindowsIntegrationSettings Windows { get; set; } = new();
    public Dictionary<string, string> AppAliases { get; set; } = CreateDefaultAppAliases();

    public static KarosSettings CreateDefault() => new();

    public static Dictionary<string, string> CreateDefaultAppAliases() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["code"] = "Visual Studio Code",
        ["vscode"] = "Visual Studio Code",
        ["ps"] = "Adobe Photoshop",
        ["photoshop"] = "Adobe Photoshop",
        ["brave"] = "Brave",
        ["chrome"] = "Google Chrome",
        ["edge"] = "Microsoft Edge",
        ["whatsapp"] = "WhatsApp",
        ["wa"] = "WhatsApp",
        ["notepad"] = "Notepad",
        ["paint"] = "Paint",
        ["spotify"] = "Spotify",
        ["discord"] = "Discord",
        ["explorer"] = "explorer.exe"
    };
}

public sealed class AppearanceSettings
{
    public string DesktopBackground { get; set; } = "#0000AA";
    public string DesktopForeground { get; set; } = "auto";
    public string PanelBackground { get; set; } = "#F2F5F9";
    public string PanelForeground { get; set; } = "auto";
    public string BorderColor { get; set; } = "#7A96B8";
    public string AccentColor { get; set; } = "#AA0000";
    public string BackgroundMode { get; set; } = "solid"; // "solid" | "image"
    public string BackgroundImageFileName { get; set; } = string.Empty;
    public string ImageFit { get; set; } = "cover"; // "cover" | "contain" | "stretch" | "center" | "tile"
}

public sealed class WidgetSettings
{
    public bool ShowWidgets { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowCalendar { get; set; } = true;
    public bool ShowTodo { get; set; } = true;
    public int InsetLeft { get; set; } = 28;
    public int InsetTop { get; set; } = 28;
    public int Gap { get; set; } = 8;
    public int TopCellWidth { get; set; } = 248;
    public int TopRowHeight { get; set; } = 212;
    public int TodoHeight { get; set; } = 248;
    public bool? Use24HourClockOverride { get; set; } = null;
    public int? FirstDayOfWeekOverride { get; set; } = null; // 0=Sun..6=Sat, null=Windows locale
}

public sealed class TerminalSettings
{
    public string PromptUser { get; set; } = "kartik";
    public string PromptHost { get; set; } = "karos";
    public string BackgroundColor { get; set; } = "#000000";
    public string ForegroundColor { get; set; } = "#FFFFFF";
    public string TitleBarBackground { get; set; } = "#D0DFEE";
    public string TitleBarForeground { get; set; } = "#111827";
    public string BorderColor { get; set; } = "#4D6C8F";
    public string FontFamily { get; set; } = "Consolas";
    public int FontSize { get; set; } = 14;
    public int Width { get; set; } = 780;
    public int Height { get; set; } = 480;
    public int? Left { get; set; } = null;
    public int? Top { get; set; } = null;
    public bool BlurWallpaperBehindTerminal { get; set; } = true;
    public string Hotkey { get; set; } = "Ctrl+Space";
    public List<string> CommandHistory { get; set; } = [];
}

public sealed class PerformanceSettings
{
    public bool PauseOnFullscreen { get; set; } = true;
    public bool PauseOnMaximizedWindow { get; set; } = true;
    public bool PauseOnSessionLock { get; set; } = true;
    public bool PauseOnDisplayOff { get; set; } = true;
    public bool PauseOnSleep { get; set; } = true;
}

public sealed class WindowsIntegrationSettings
{
    public bool AutoHideTaskbar { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
    public bool OpenTerminalOnEmptyDesktopDoubleClick { get; set; } = true;
}
