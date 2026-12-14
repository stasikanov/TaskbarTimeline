using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TaskbarTimeline.Services;

public readonly record struct AccentPaletteColors(
    System.Windows.Media.Color Accent,
    System.Windows.Media.Color AccentHover,
    System.Windows.Media.Color AccentPressed,
    System.Windows.Media.Color AccentForeground);

public static class SystemThemeHelper
{
    public static bool IsAppsLightTheme()
    {
        try
        {
            using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            object? val = personalize?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSystemLightTheme()
    {
        try
        {
            using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            object? val = personalize?.GetValue("SystemUsesLightTheme") ?? personalize?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    public static AccentPaletteColors GetDarkModeAccentPalette() => GetAccentPalette(isLightTheme: false);

    public static AccentPaletteColors GetAccentPalette(bool isLightTheme)
    {
        if (TryReadExplorerAccentPalette(isLightTheme, out AccentPaletteColors explorerPalette))
        {
            return explorerPalette;
        }

        System.Windows.Media.Color baseColor = TryReadDwmAccentColor()
            ?? TryReadSystemGlassColor()
            ?? (isLightTheme
                ? System.Windows.Media.Color.FromRgb(0x00, 0x5F, 0xB8)
                : System.Windows.Media.Color.FromRgb(0x60, 0xCD, 0xFF));

        double lum = 0.299 * baseColor.R + 0.587 * baseColor.G + 0.114 * baseColor.B;
        System.Windows.Media.Color accent;
        System.Windows.Media.Color hover;
        System.Windows.Media.Color pressed;

        if (isLightTheme)
        {
            accent = lum > 140.0 ? BlendWithBlack(baseColor, 0.25) : baseColor;
            hover = BlendWithWhite(accent, 0.10);
            pressed = BlendWithBlack(accent, 0.12);
        }
        else
        {
            accent = lum < 110.0 ? BlendWithWhite(baseColor, 0.28) : baseColor;
            hover = BlendWithWhite(accent, 0.12);
            pressed = BlendWithBlack(accent, 0.10);
        }

        return new AccentPaletteColors(accent, hover, pressed, ComputeForegroundForAccent(accent));
    }

    public static void ApplyAccentResources(ResourceDictionary resources)
    {
        ApplyThemeResources(resources, null);
    }

    public static void ApplyThemeResources(ResourceDictionary resources, bool? forceLightMode = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        bool isLight = forceLightMode ?? IsAppsLightTheme();
        AccentPaletteColors palette = GetAccentPalette(isLight);

        resources["AccentBrush"] = CreateFrozenBrush(palette.Accent);
        resources["AccentHoverBrush"] = CreateFrozenBrush(palette.AccentHover);
        resources["AccentPressedBrush"] = CreateFrozenBrush(palette.AccentPressed);
        resources["AccentForegroundBrush"] = CreateFrozenBrush(palette.AccentForeground);

        if (isLight)
        {
            SetBrush(resources, "WindowBgBrush", 0xF3, 0xF3, 0xF3);
            SetBrush(resources, "SidebarBgBrush", 0xF3, 0xF3, 0xF3);
            SetBrush(resources, "DividerBrush", 0xE5, 0xE5, 0xE5);

            SetBrush(resources, "CardBgBrush", 0xFB, 0xFB, 0xFB);
            SetBrush(resources, "CardHoverBgBrush", 0xF6, 0xF6, 0xF6);
            SetBrush(resources, "CardBorderBrush", 0xE5, 0xE5, 0xE5);

            SetBrush(resources, "CardInnerBgBrush", 0xF5, 0xF5, 0xF5);
            SetBrush(resources, "SubCardBgBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "SubCardBorderBrush", 0xE2, 0xE2, 0xE2);
            SetBrush(resources, "AddCardBgBrush", 0xF8, 0xF8, 0xF8);

            SetBrush(resources, "PreviewBoxBgBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "PreviewBoxBorderBrush", 0xE2, 0xE2, 0xE2);

            SetBrush(resources, "TextPrimaryBrush", 0x1A, 0x1A, 0x1A);
            SetBrush(resources, "TextSecondaryBrush", 0x3F, 0x3F, 0x46);
            SetBrush(resources, "TextMutedBrush", 0x5F, 0x5F, 0x5F);
            SetBrush(resources, "IconMutedBrush", 0x5F, 0x5F, 0x5F);

            SetBrush(resources, "ControlBgBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "ControlHoverBgBrush", 0xF9, 0xF9, 0xF9);
            SetBrush(resources, "ControlPressedBgBrush", 0xF2, 0xF2, 0xF2);
            SetBrush(resources, "ControlFocusBgBrush", 0xFF, 0xFF, 0xFF);

            SetBrush(resources, "ControlBorderBrush", 0xD1, 0xD1, 0xD1);
            SetBrush(resources, "ControlHoverBorderBrush", 0xB8, 0xB8, 0xB8);
            SetBrush(resources, "ControlFocusBorderBrush", 0xD1, 0xD1, 0xD1);

            SetBrush(resources, "NavHoverBgBrush", 0xEA, 0xEA, 0xEA);
            SetBrush(resources, "NavSelectedBgBrush", 0xE6, 0xE6, 0xE6);

            SetBrush(resources, "PopupBgBrush", 0xF9, 0xF9, 0xF9);
            SetBrush(resources, "PopupBorderBrush", 0xD6, 0xD6, 0xD6);
            SetBrush(resources, "PopupItemHoverBrush", 0xEC, 0xEC, 0xEC);
            SetBrush(resources, "PopupItemSelectedBrush", 0xE8, 0xE8, 0xE8);

            SetBrush(resources, "ToggleOffBgBrush", 0xF5, 0xF5, 0xF5);
            SetBrush(resources, "ToggleOffHoverBgBrush", 0xEA, 0xEA, 0xEA);
            SetBrush(resources, "ToggleOffBorderBrush", 0x76, 0x76, 0x76);
            SetBrush(resources, "ToggleOffHoverBorderBrush", 0x55, 0x55, 0x55);
            SetBrush(resources, "ToggleOffThumbBrush", 0x5F, 0x5F, 0x5F);

            SetBrush(resources, "SliderTrackBgBrush", 0xCC, 0xCC, 0xCC);
            SetBrush(resources, "SliderThumbOuterBgBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "SliderThumbOuterBorderBrush", 0xC2, 0xC2, 0xC2);

            SetBrush(resources, "ScrollThumbBrush", 0xB8, 0xB8, 0xB8);
            SetBrush(resources, "ScrollThumbHoverBrush", 0x8E, 0x8E, 0x8E);

            SetBrushArgb(resources, "SwatchBorderBrush", 0x66, 0x00, 0x00, 0x00);
            SetBrush(resources, "SuccessTextBrush", 0x0F, 0x7B, 0x0F);
        }
        else
        {
            SetBrush(resources, "WindowBgBrush", 0x20, 0x20, 0x20);
            SetBrush(resources, "SidebarBgBrush", 0x20, 0x20, 0x20);
            SetBrush(resources, "DividerBrush", 0x2D, 0x2D, 0x2D);

            SetBrush(resources, "CardBgBrush", 0x2B, 0x2B, 0x2B);
            SetBrush(resources, "CardHoverBgBrush", 0x32, 0x32, 0x32);
            SetBrush(resources, "CardBorderBrush", 0x37, 0x37, 0x37);

            SetBrush(resources, "CardInnerBgBrush", 0x25, 0x25, 0x25);
            SetBrush(resources, "SubCardBgBrush", 0x2E, 0x2E, 0x2E);
            SetBrush(resources, "SubCardBorderBrush", 0x3E, 0x3E, 0x3E);
            SetBrush(resources, "AddCardBgBrush", 0x2A, 0x2A, 0x2A);

            SetBrush(resources, "PreviewBoxBgBrush", 0x26, 0x26, 0x26);
            SetBrush(resources, "PreviewBoxBorderBrush", 0x35, 0x35, 0x35);

            SetBrush(resources, "TextPrimaryBrush", 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "TextSecondaryBrush", 0xD4, 0xD4, 0xD4);
            SetBrush(resources, "TextMutedBrush", 0xA3, 0xA3, 0xA3);
            SetBrush(resources, "IconMutedBrush", 0xA3, 0xA3, 0xA3);

            SetBrush(resources, "ControlBgBrush", 0x2D, 0x2D, 0x2D);
            SetBrush(resources, "ControlHoverBgBrush", 0x35, 0x35, 0x35);
            SetBrush(resources, "ControlPressedBgBrush", 0x27, 0x27, 0x27);
            SetBrush(resources, "ControlFocusBgBrush", 0x24, 0x24, 0x24);

            SetBrush(resources, "ControlBorderBrush", 0x45, 0x45, 0x45);
            SetBrush(resources, "ControlHoverBorderBrush", 0x58, 0x58, 0x58);
            SetBrush(resources, "ControlFocusBorderBrush", 0x3D, 0x3D, 0x3D);

            SetBrush(resources, "NavHoverBgBrush", 0x2A, 0x2A, 0x2A);
            SetBrush(resources, "NavSelectedBgBrush", 0x2D, 0x2D, 0x2D);

            SetBrush(resources, "PopupBgBrush", 0x2C, 0x2C, 0x2C);
            SetBrush(resources, "PopupBorderBrush", 0x45, 0x45, 0x45);
            SetBrush(resources, "PopupItemHoverBrush", 0x3A, 0x3A, 0x3A);
            SetBrush(resources, "PopupItemSelectedBrush", 0x33, 0x33, 0x33);

            SetBrush(resources, "ToggleOffBgBrush", 0x2A, 0x2A, 0x2A);
            SetBrush(resources, "ToggleOffHoverBgBrush", 0x36, 0x36, 0x36);
            SetBrush(resources, "ToggleOffBorderBrush", 0x8A, 0x8A, 0x8A);
            SetBrush(resources, "ToggleOffHoverBorderBrush", 0xB0, 0xB0, 0xB0);
            SetBrush(resources, "ToggleOffThumbBrush", 0xD4, 0xD4, 0xD4);

            SetBrush(resources, "SliderTrackBgBrush", 0x48, 0x48, 0x48);
            SetBrush(resources, "SliderThumbOuterBgBrush", 0x3A, 0x3A, 0x3A);
            SetBrush(resources, "SliderThumbOuterBorderBrush", 0x58, 0x58, 0x58);

            SetBrush(resources, "ScrollThumbBrush", 0x4A, 0x4F, 0x5E);
            SetBrush(resources, "ScrollThumbHoverBrush", 0x6B, 0x72, 0x80);

            SetBrushArgb(resources, "SwatchBorderBrush", 0x88, 0xFF, 0xFF, 0xFF);
            SetBrush(resources, "SuccessTextBrush", 0x6C, 0xCB, 0x5F);
        }
    }

    private static bool TryReadExplorerAccentPalette(bool isLightTheme, out AccentPaletteColors palette)
    {
        palette = default;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", false);
            if (key?.GetValue("AccentPalette") is byte[] bytes && bytes.Length >= 24)
            {
                if (isLightTheme)
                {
                    System.Windows.Media.Color baseCol = System.Windows.Media.Color.FromRgb(bytes[12], bytes[13], bytes[14]);
                    System.Windows.Media.Color dark1 = System.Windows.Media.Color.FromRgb(bytes[16], bytes[17], bytes[18]);
                    System.Windows.Media.Color dark2 = System.Windows.Media.Color.FromRgb(bytes[20], bytes[21], bytes[22]);

                    palette = new AccentPaletteColors(
                        Accent: dark1,
                        AccentHover: baseCol,
                        AccentPressed: dark2,
                        AccentForeground: ComputeForegroundForAccent(dark1));
                }
                else
                {
                    System.Windows.Media.Color light3 = System.Windows.Media.Color.FromRgb(bytes[0], bytes[1], bytes[2]);
                    System.Windows.Media.Color light2 = System.Windows.Media.Color.FromRgb(bytes[4], bytes[5], bytes[6]);
                    System.Windows.Media.Color light1 = System.Windows.Media.Color.FromRgb(bytes[8], bytes[9], bytes[10]);

                    palette = new AccentPaletteColors(
                        Accent: light2,
                        AccentHover: light3,
                        AccentPressed: light1,
                        AccentForeground: ComputeForegroundForAccent(light2));
                }
                return true;
            }
        }
        catch
        {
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

    private static void SetBrush(ResourceDictionary resources, string key, byte r, byte g, byte b)
        => resources[key] = CreateFrozenBrush(System.Windows.Media.Color.FromRgb(r, g, b));

    private static void SetBrushArgb(ResourceDictionary resources, string key, byte a, byte r, byte g, byte b)
        => resources[key] = CreateFrozenBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));

    private static SolidColorBrush CreateFrozenBrush(System.Windows.Media.Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
}
