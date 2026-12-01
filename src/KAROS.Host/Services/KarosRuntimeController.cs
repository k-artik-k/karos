using System.Globalization;
using System.Text.Json;
using KAROS.Core.Models;
using KAROS.Core.Services;
using KAROS.Core.Settings;
using KAROS.Core.Tasks;
using KAROS.Host.Desktop;
using KAROS.Host.Diagnostics;
using KAROS.Host.Input;
using KAROS.Host.WebView;

namespace KAROS.Host.Services;

/// <summary>
/// Central coordinator connecting persistence (SettingsStore, TaskRepository),
/// the wallpaper renderer, the widget hit-test overlay, and native windows.
/// </summary>
public sealed class KarosRuntimeController : IDisposable
{
    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly AppPaths _paths;
    private readonly SettingsStore _settingsStore;
    private readonly TaskRepository _taskRepository;
    private readonly WallpaperAssetService _assetService;
    private readonly MonitorManager _monitorManager;
    private readonly CrashLogger _logger;
    private readonly WallpaperForm _wallpaperForm;
    private readonly WidgetInputOverlay? _inputOverlay;
    private readonly System.Windows.Forms.Timer _overlayZTimer;

    public KarosSettings Settings { get; private set; }
    public event Action<KarosSettings>? SettingsChanged;
    public event Action? TasksChanged;

    public KarosRuntimeController(
        AppPaths paths,
        SettingsStore settingsStore,
        TaskRepository taskRepository,
        WallpaperAssetService assetService,
        MonitorManager monitorManager,
        CrashLogger logger,
        WallpaperForm wallpaperForm,
        WidgetInputOverlay? inputOverlay)
    {
        _paths = paths;
        _settingsStore = settingsStore;
        _taskRepository = taskRepository;
        _assetService = assetService;
        _monitorManager = monitorManager;
        _logger = logger;
        _wallpaperForm = wallpaperForm;
        _inputOverlay = inputOverlay;

        Settings = _settingsStore.Load();

        _wallpaperForm.RendererReady += PushFullStateToRenderer;
        _wallpaperForm.RendererActionReceived += HandleRendererAction;

        if (_inputOverlay is not null)
        {
            _inputOverlay.PointerForwarded += (kind, x, y, delta) =>
                _wallpaperForm.ForwardPointerEvent(kind, x, y, delta);

            _inputOverlay.InlineAddSubmitted += text =>
            {
                AddTask(text);
            };

            _inputOverlay.InlineEditSubmitted += (id, text) =>
            {
                UpdateTask(id, text);
            };
        }

        _overlayZTimer = new System.Windows.Forms.Timer { Interval = 900 };
        _overlayZTimer.Tick += (_, _) => _inputOverlay?.SyncZOrder();
        if (_inputOverlay is not null)
        {
            _overlayZTimer.Start();
        }
    }

    public void UpdateSettings(Action<KarosSettings> mutator)
    {
        mutator(Settings);
        _settingsStore.Save(Settings);
        PushFullStateToRenderer();
        SettingsChanged?.Invoke(Settings);
    }

    public void ResetColorsToDefaults()
    {
        var defaults = KarosSettings.CreateDefault();
        Settings.Appearance = defaults.Appearance;
        Settings.Terminal.BackgroundColor = defaults.Terminal.BackgroundColor;
        Settings.Terminal.ForegroundColor = defaults.Terminal.ForegroundColor;
        Settings.Terminal.TitleBarBackground = defaults.Terminal.TitleBarBackground;
        Settings.Terminal.TitleBarForeground = defaults.Terminal.TitleBarForeground;
        Settings.Terminal.BorderColor = defaults.Terminal.BorderColor;
        _settingsStore.Save(Settings);
        PushFullStateToRenderer();
        SettingsChanged?.Invoke(Settings);
    }

    public void ResetAllSettingsToDefaults()
    {
        Settings = _settingsStore.ResetToDefaults();
        PushFullStateToRenderer();
        SettingsChanged?.Invoke(Settings);
    }

    public TodoTask AddTask(string text)
    {
        var created = _taskRepository.AddTask(text);
        PushFullStateToRenderer();
        TasksChanged?.Invoke();
        return created;
    }

    public bool UpdateTask(long id, string newText)
    {
        bool updated = _taskRepository.UpdateTask(id, newText);
        if (updated)
        {
            PushFullStateToRenderer();
            TasksChanged?.Invoke();
        }
        return updated;
    }

    public bool DeleteTask(long id)
    {
        bool deleted = _taskRepository.DeleteTask(id);
        if (deleted)
        {
            PushFullStateToRenderer();
            TasksChanged?.Invoke();
        }
        return deleted;
    }

    public CompletedTaskLog? CompleteTask(long id)
    {
        var log = _taskRepository.CompleteTask(id);
        if (log is not null)
        {
            PushFullStateToRenderer();
            TasksChanged?.Invoke();
        }
        return log;
    }

    public IReadOnlyList<TodoTask> GetActiveTasks() => _taskRepository.GetActiveTasks();
    public IReadOnlyList<CompletedTaskLog> GetCompletedLogs(int limit = 100) => _taskRepository.GetCompletedLogs(limit);

    public string ImportWallpaperImage(string sourcePath)
    {
        var storedFile = _assetService.ImportImage(sourcePath);
        UpdateSettings(s =>
        {
            s.Appearance.BackgroundMode = "image";
            s.Appearance.BackgroundImageFileName = storedFile;
        });
        return storedFile;
    }

    public void PushFullStateToRenderer()
    {
        try
        {
            var app = Settings.Appearance;
            var desktopBg = ColorService.TryNormalizeHexColor(app.DesktopBackground, out var dbg) ? dbg : "#0000AA";
            var panelBg = ColorService.TryNormalizeHexColor(app.PanelBackground, out var pbg) ? pbg : "#000080";
            var borderCol = ColorService.TryNormalizeHexColor(app.BorderColor, out var bcol) ? bcol : "#B8B8C8";
            var accentCol = ColorService.TryNormalizeHexColor(app.AccentColor, out var acol) ? acol : "#AA0000";

            var desktopFg = ColorService.ResolveForeground(desktopBg, app.DesktopForeground);
            var panelFg = ColorService.ResolveForeground(panelBg, app.PanelForeground);

            var imageUrl = string.Empty;
            if (string.Equals(app.BackgroundMode, "image", StringComparison.OrdinalIgnoreCase) &&
                _assetService.ResolveAssetPath(app.BackgroundImageFileName) is not null)
            {
                imageUrl = $"https://karos-assets.local/{Uri.EscapeDataString(app.BackgroundImageFileName)}";
            }

            bool use24h = Settings.Widgets.Use24HourClockOverride ?? DetectWindows24HourPreference();
            int firstDow = Settings.Widgets.FirstDayOfWeekOverride ?? (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;

            var tasks = _taskRepository.GetActiveTasks()
                .Select(t => new { t.Id, t.Text, t.CreatedAtUtc })
                .ToArray();

            var dto = new
            {
                appearance = new
                {
                    desktopBackground = desktopBg,
                    desktopForeground = desktopFg,
                    panelBackground = panelBg,
                    panelForeground = panelFg,
                    borderColor = borderCol,
                    accentColor = accentCol,
                    backgroundMode = string.IsNullOrEmpty(imageUrl) ? "solid" : "image",
                    backgroundImageUrl = imageUrl,
                    imageFit = app.ImageFit
                },
                widgets = new
                {
                    Settings.Widgets.ShowWidgets,
                    Settings.Widgets.ShowClock,
                    Settings.Widgets.ShowCalendar,
                    Settings.Widgets.ShowTodo,
                    Settings.Widgets.InsetLeft,
                    Settings.Widgets.InsetTop,
                    Settings.Widgets.Gap,
                    Settings.Widgets.TopCellWidth,
                    Settings.Widgets.TopRowHeight,
                    Settings.Widgets.TodoHeight,
                    use24HourClock = use24h,
                    firstDayOfWeek = firstDow
                },
                tasks,
                blurActive = _wallpaperForm.IsTerminalBlurActive
            };

            var json = JsonSerializer.Serialize(dto, CamelJson);
            _wallpaperForm.SendStateJson(json);
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to push state to renderer.", ex);
        }
    }

    private void HandleRendererAction(ValidatedIpcMessage msg)
    {
        try
        {
            switch (msg.Action)
            {
                case "todoAdd":
                    if (msg.Payload.TryGetProperty("text", out var addText))
                    {
                        var val = addText.GetString();
                        if (!string.IsNullOrWhiteSpace(val)) AddTask(val);
                    }
                    break;

                case "todoComplete":
                    if (msg.Payload.TryGetProperty("id", out var compId) && compId.TryGetInt64(out long cId))
                    {
                        CompleteTask(cId);
                    }
                    break;

                case "todoEdit":
                    if (msg.Payload.TryGetProperty("id", out var editId) && editId.TryGetInt64(out long eId) &&
                        msg.Payload.TryGetProperty("text", out var editText))
                    {
                        var val = editText.GetString();
                        if (!string.IsNullOrWhiteSpace(val)) UpdateTask(eId, val);
                    }
                    break;

                case "todoDelete":
                    if (msg.Payload.TryGetProperty("id", out var delId) && delId.TryGetInt64(out long dId))
                    {
                        DeleteTask(dId);
                    }
                    break;

                case "widgetBoundsUpdate":
                    if (_inputOverlay is not null &&
                        msg.Payload.TryGetProperty("interactiveRects", out var arr) &&
                        arr.ValueKind == JsonValueKind.Array)
                    {
                        var rects = new List<Rectangle>();
                        foreach (var item in arr.EnumerateArray())
                        {
                            int x = item.TryGetProperty("x", out var px) ? px.GetInt32() : 0;
                            int y = item.TryGetProperty("y", out var py) ? py.GetInt32() : 0;
                            int w = item.TryGetProperty("width", out var pw) ? pw.GetInt32() : 0;
                            int h = item.TryGetProperty("height", out var ph) ? ph.GetInt32() : 0;
                            if (w > 0 && h > 0) rects.Add(new Rectangle(x, y, w, h));
                        }
                        _inputOverlay.ApplyInteractiveRegion(rects);
                    }
                    break;

                case "requestInlineAdd":
                {
                    var rect = ReadRect(msg.Payload);
                    if (_inputOverlay is not null)
                    {
                        _inputOverlay.ShowInlineTaskInput(rect, null, string.Empty);
                    }
                    else
                    {
                        ShowSafeModeInlinePrompt(rect, null, string.Empty);
                    }
                    break;
                }

                case "requestInlineEdit":
                    if (msg.Payload.TryGetProperty("id", out var eid) && eid.TryGetInt64(out long taskId))
                    {
                        var rect = ReadRect(msg.Payload);
                        var current = msg.Payload.TryGetProperty("text", out var txt) ? txt.GetString() ?? string.Empty : string.Empty;
                        if (_inputOverlay is not null)
                        {
                            _inputOverlay.ShowInlineTaskInput(rect, taskId, current);
                        }
                        else
                        {
                            ShowSafeModeInlinePrompt(rect, taskId, current);
                        }
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Error handling renderer action '{msg.Action}'.", ex);
        }
    }

    private void ShowSafeModeInlinePrompt(Rectangle clientRect, long? editTaskId, string initialText)
    {
        var screenPt = _wallpaperForm.PointToScreen(new Point(clientRect.Left, clientRect.Top));
        var box = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            TopMost = true,
            Bounds = new Rectangle(screenPt.X, screenPt.Y, Math.Max(220, clientRect.Width), Math.Clamp(clientRect.Height, 26, 36)),
            BackColor = Color.FromArgb(0xD4, 0xD0, 0xC8),
            Padding = new Padding(2)
        };
        var tb = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 10.5f),
            BackColor = Color.Black,
            ForeColor = Color.White,
            Text = initialText
        };
        bool committed = false;
        tb.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                committed = true;
                var val = tb.Text.Trim();
                if (!string.IsNullOrEmpty(val))
                {
                    if (editTaskId.HasValue) UpdateTask(editTaskId.Value, val);
                    else AddTask(val);
                }
                box.Close();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                box.Close();
            }
        };
        box.Deactivate += (_, _) => { if (!committed && !box.IsDisposed) box.Close(); };
        box.Controls.Add(tb);
        box.Show();
        tb.Focus();
        tb.SelectAll();
    }

    private static Rectangle ReadRect(JsonElement el)
    {
        int x = el.TryGetProperty("x", out var px) ? px.GetInt32() : 32;
        int y = el.TryGetProperty("y", out var py) ? py.GetInt32() : 280;
        int w = el.TryGetProperty("width", out var pw) ? pw.GetInt32() : 420;
        int h = el.TryGetProperty("height", out var ph) ? ph.GetInt32() : 28;
        return new Rectangle(x, y, w, h);
    }

    private static bool DetectWindows24HourPreference()
    {
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
        return pattern.Contains('H');
    }

    public void Dispose()
    {
        _overlayZTimer.Stop();
        _overlayZTimer.Dispose();
    }
}
