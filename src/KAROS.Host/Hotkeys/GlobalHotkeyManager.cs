using KAROS.Host.Win32;

namespace KAROS.Host.Hotkeys;

public sealed record HotkeyRegistrationResult(bool Success, string Shortcut, string ErrorMessage);

/// <summary>
/// Registers the global terminal toggle shortcut using Win32 RegisterHotKey
/// (no low-level keyboard hook) and reports conflicts clearly.
/// </summary>
public sealed class GlobalHotkeyManager : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x4B41; // "KA"
    private bool _isRegistered;
    private string _activeShortcut = "Ctrl+Space";

    public event Action? HotkeyPressed;
    public HotkeyRegistrationResult LastResult { get; private set; } = new(false, "Ctrl+Space", "Not registered yet.");

    public GlobalHotkeyManager()
    {
        CreateHandle(new CreateParams());
    }

    public HotkeyRegistrationResult Register(string shortcutText)
    {
        Unregister();

        if (!TryParseShortcut(shortcutText, out uint mods, out uint vk, out string normalized, out string parseError))
        {
            LastResult = new HotkeyRegistrationResult(false, shortcutText, parseError);
            return LastResult;
        }

        bool ok = NativeMethods.RegisterHotKey(Handle, HotkeyId, mods | NativeMethods.MOD_NOREPEAT, vk);
        if (!ok)
        {
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            string msg = err == 1409
                ? $"Shortcut '{normalized}' is already registered by another application (Win32 error 1409)."
                : $"Failed to register shortcut '{normalized}' (Win32 error {err}).";
            LastResult = new HotkeyRegistrationResult(false, normalized, msg);
            return LastResult;
        }

        _isRegistered = true;
        _activeShortcut = normalized;
        LastResult = new HotkeyRegistrationResult(true, normalized, $"Registered global hotkey '{normalized}'.");
        return LastResult;
    }

    public void Unregister()
    {
        if (_isRegistered && Handle != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(Handle, HotkeyId);
            _isRegistered = false;
        }
    }

    public static bool TryParseShortcut(
        string? text,
        out uint modifiers,
        out uint virtualKey,
        out string normalized,
        out string error)
    {
        modifiers = 0;
        virtualKey = 0;
        normalized = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Shortcut cannot be empty.";
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            error = "Shortcut must include at least one modifier (Ctrl, Alt, Shift, Win) and a key, e.g. Ctrl+Space.";
            return false;
        }

        var modNames = new List<string>();
        string? keyName = null;

        foreach (var rawPart in parts)
        {
            var upper = rawPart.ToUpperInvariant();
            switch (upper)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= NativeMethods.MOD_CONTROL;
                    if (!modNames.Contains("Ctrl")) modNames.Add("Ctrl");
                    break;
                case "ALT":
                    modifiers |= NativeMethods.MOD_ALT;
                    if (!modNames.Contains("Alt")) modNames.Add("Alt");
                    break;
                case "SHIFT":
                    modifiers |= NativeMethods.MOD_SHIFT;
                    if (!modNames.Contains("Shift")) modNames.Add("Shift");
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= NativeMethods.MOD_WIN;
                    if (!modNames.Contains("Win")) modNames.Add("Win");
                    break;
                default:
                    if (keyName is not null)
                    {
                        error = $"Multiple primary keys specified ('{keyName}' and '{rawPart}').";
                        return false;
                    }
                    keyName = rawPart;
                    break;
            }
        }

        if (modifiers == 0)
        {
            error = "A modifier key (Ctrl, Alt, Shift, or Win) is required so keys like Space are never bound globally.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(keyName))
        {
            error = "Missing primary key name (e.g. Space, T, K, F12).";
            return false;
        }

        if (string.Equals(keyName, "Space", StringComparison.OrdinalIgnoreCase))
        {
            virtualKey = (uint)Keys.Space;
            keyName = "Space";
        }
        else if (Enum.TryParse<Keys>(keyName, ignoreCase: true, out var parsedKey) && parsedKey != Keys.None)
        {
            virtualKey = (uint)parsedKey;
            keyName = parsedKey.ToString();
        }
        else
        {
            error = $"Unrecognized key '{keyName}'.";
            return false;
        }

        normalized = $"{string.Join("+", modNames)}+{keyName}";
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            HotkeyPressed?.Invoke();
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}
