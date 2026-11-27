using System.Globalization;

namespace KAROS.Core.Services;

/// <summary>
/// Parses 6-digit hex colors and classic 2-digit Windows CMD COLOR codes,
/// and computes WCAG relative luminance for automatic readable foreground contrast.
/// </summary>
public static class ColorService
{
    private static readonly Dictionary<char, string> CmdPalette = new()
    {
        ['0'] = "#000000", // Black
        ['1'] = "#000080", // Blue
        ['2'] = "#008000", // Green
        ['3'] = "#008080", // Aqua
        ['4'] = "#800000", // Red
        ['5'] = "#800080", // Purple
        ['6'] = "#808000", // Yellow / Olive
        ['7'] = "#C0C0C0", // White / Silver
        ['8'] = "#808080", // Gray
        ['9'] = "#0000FF", // Light Blue
        ['A'] = "#00FF00", // Light Green
        ['B'] = "#00FFFF", // Light Aqua
        ['C'] = "#FF0000", // Light Red
        ['D'] = "#FF00FF", // Light Purple
        ['E'] = "#FFFF00", // Light Yellow
        ['F'] = "#FFFFFF", // Bright White
    };

    public static bool TryNormalizeHexColor(string? input, out string hex)
    {
        hex = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var trimmed = input.Trim();
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length == 3 && trimmed.All(Uri.IsHexDigit))
        {
            var r = trimmed[0];
            var g = trimmed[1];
            var b = trimmed[2];
            hex = $"#{r}{r}{g}{g}{b}{b}".ToUpperInvariant();
            return true;
        }

        if (trimmed.Length == 6 && trimmed.All(Uri.IsHexDigit))
        {
            hex = $"#{trimmed.ToUpperInvariant()}";
            return true;
        }

        return false;
    }

    public static bool TryParseCmdColorCode(string? input, out string backgroundHex, out string foregroundHex)
    {
        backgroundHex = string.Empty;
        foregroundHex = string.Empty;

        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim().ToUpperInvariant();
        if (s.Length != 2) return false;

        if (!CmdPalette.TryGetValue(s[0], out var bg) || !CmdPalette.TryGetValue(s[1], out var fg))
        {
            return false;
        }

        if (s[0] == s[1])
        {
            // Classic CMD rejects identical fg/bg codes
            return false;
        }

        backgroundHex = bg;
        foregroundHex = fg;
        return true;
    }

    public static string ResolveForeground(string backgroundHex, string? configuredForeground)
    {
        if (!string.IsNullOrWhiteSpace(configuredForeground) &&
            !string.Equals(configuredForeground.Trim(), "auto", StringComparison.OrdinalIgnoreCase) &&
            TryNormalizeHexColor(configuredForeground, out var explicitFg))
        {
            return explicitFg;
        }

        return GetAutoContrastForeground(backgroundHex);
    }

    public static string GetAutoContrastForeground(string backgroundHex)
    {
        double luminance = ComputeRelativeLuminance(backgroundHex);
        // Compare WCAG contrast against pure white vs pure black
        double whiteContrast = (1.0 + 0.05) / (luminance + 0.05);
        double blackContrast = (luminance + 0.05) / (0.0 + 0.05);
        return whiteContrast >= blackContrast ? "#FFFFFF" : "#000000";
    }

    public static double ComputeRelativeLuminance(string hexColor)
    {
        if (!TryNormalizeHexColor(hexColor, out var norm))
        {
            return 0.0;
        }

        int r8 = int.Parse(norm.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int g8 = int.Parse(norm.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int b8 = int.Parse(norm.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        static double Linearize(int channel)
        {
            double srgb = channel / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        double r = Linearize(r8);
        double g = Linearize(g8);
        double b = Linearize(b8);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    public static (byte R, byte G, byte B) ParseRgb(string hexColor)
    {
        if (!TryNormalizeHexColor(hexColor, out var norm))
        {
            return (0, 0, 0);
        }

        return (
            byte.Parse(norm.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(norm.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(norm.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        );
    }
}
