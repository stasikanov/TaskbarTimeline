using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TaskbarTimeline.Services;

public readonly record struct AccentPaletteColors(
    System.Windows.Media.Color Accent,
    System.Windows.Media.Color AccentHover,
    System.Windows.Media.Color AccentPressed,
    System.Windows.Media.Color AccentForeground);

/// <summary>
/// Reads Windows 11 system accent colors (Explorer AccentPalette / DWM AccentColor / SystemParameters)
/// and applies dynamic frozen SolidColorBrush resources to WPF UI windows.
/// </summary>
public static class SystemThemeHelper
{
    public static AccentPaletteColors GetDarkModeAccentPalette()
    {
        if (TryReadExplorerDarkAccentPalette(out AccentPaletteColors explorerPalette))
        {
            return explorerPalette;
        }

        System.Windows.Media.Color baseColor = TryReadDwmAccentColor()
            ?? TryReadSystemGlassColor()
            ?? System.Windows.Media.Color.FromRgb(0x60, 0xCD, 0xFF);

        // Ensure good contrast on dark Win11 surfaces (#202020 / #2B2B2B)
        double lum = 0.299 * baseColor.R + 0.587 * baseColor.G + 0.114 * baseColor.B;
        System.Windows.Media.Color accent = lum < 110.0 ? BlendWithWhite(baseColor, 0.28) : baseColor;
        System.Windows.Media.Color hover = BlendWithWhite(accent, 0.12);
        System.Windows.Media.Color pressed = BlendWithBlack(accent, 0.10);

        return new AccentPaletteColors(accent, hover, pressed, ComputeForegroundForAccent(accent));
    }

    public static void ApplyAccentResources(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        AccentPaletteColors palette = GetDarkModeAccentPalette();

        resources["AccentBrush"] = CreateFrozenBrush(palette.Accent);
        resources["AccentHoverBrush"] = CreateFrozenBrush(palette.AccentHover);
        resources["AccentPressedBrush"] = CreateFrozenBrush(palette.AccentPressed);
        resources["AccentForegroundBrush"] = CreateFrozenBrush(palette.AccentForeground);
    }

    private static bool TryReadExplorerDarkAccentPalette(out AccentPaletteColors palette)
    {
        palette = default;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", false);
            if (key?.GetValue("AccentPalette") is byte[] bytes && bytes.Length >= 16)
            {
                // Entry 0 = Light3, Entry 1 = Light2, Entry 2 = Light1, Entry 3 = Base
                System.Windows.Media.Color light3 = System.Windows.Media.Color.FromRgb(bytes[0], bytes[1], bytes[2]);
                System.Windows.Media.Color light2 = System.Windows.Media.Color.FromRgb(bytes[4], bytes[5], bytes[6]);
                System.Windows.Media.Color light1 = System.Windows.Media.Color.FromRgb(bytes[8], bytes[9], bytes[10]);

                palette = new AccentPaletteColors(
                    Accent: light2,
                    AccentHover: light3,
                    AccentPressed: light1,
                    AccentForeground: ComputeForegroundForAccent(light2));
                return true;
            }
        }
        catch
        {
            // Fall through
        }

        return false;
    }

    private static System.Windows.Media.Color? TryReadDwmAccentColor()
    {
        try
        {
            using RegistryKey? dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false);
            if (dwm?.GetValue("AccentColor") is int abgr)
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return System.Windows.Media.Color.FromRgb(r, g, b);
            }
        }
        catch
        {
            // Fall through
        }

        return null;
    }

    private static System.Windows.Media.Color? TryReadSystemGlassColor()
    {
        try
        {
            System.Windows.Media.Color glass = SystemParameters.WindowGlassColor;
            if (glass.A > 0)
            {
                return System.Windows.Media.Color.FromRgb(glass.R, glass.G, glass.B);
            }
        }
        catch
        {
            // Fall through
        }

        return null;
    }

    private static System.Windows.Media.Color ComputeForegroundForAccent(System.Windows.Media.Color accent)
    {
        double lum = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
        return lum > 135.0
            ? System.Windows.Media.Color.FromRgb(0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF);
    }

    private static System.Windows.Media.Color BlendWithWhite(System.Windows.Media.Color c, double factor)
    {
        byte r = (byte)Math.Clamp(Math.Round(c.R + (255 - c.R) * factor), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(c.G + (255 - c.G) * factor), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(c.B + (255 - c.B) * factor), 0, 255);
        return System.Windows.Media.Color.FromRgb(r, g, b);
    }

    private static System.Windows.Media.Color BlendWithBlack(System.Windows.Media.Color c, double factor)
    {
        byte r = (byte)Math.Clamp(Math.Round(c.R * (1.0 - factor)), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(c.G * (1.0 - factor)), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(c.B * (1.0 - factor)), 0, 255);
        return System.Windows.Media.Color.FromRgb(r, g, b);
    }

    private static SolidColorBrush CreateFrozenBrush(System.Windows.Media.Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
}
