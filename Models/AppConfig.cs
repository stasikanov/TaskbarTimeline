using System.Globalization;
using TaskbarTimeline.Services;

namespace TaskbarTimeline.Models;

public enum FullscreenBehavior
{
    SendToBottomThenHide,
    AlwaysHide,
    Ignore
}

/// <summary>
/// Root application configuration serialized to config/config.json.
/// Implements all Track/Taskbar, Events/Scaling, Ticks/Labels, Cursor/Hover, and Calendar/System parameters.
/// </summary>
public sealed class AppConfig
{
    // 3.1 Track & Taskbar Docking
    public MonitorDisplayMode DisplayMode { get; set; } = MonitorDisplayMode.PrimaryOnly;
    public bool MatchTaskbarColor { get; set; } = true;
    public string TaskbarColor { get; set; } = "#1C1F26";
    public double TrackOpacity { get; set; } = 0.45;
    public double HoverBackgroundOpacity { get; set; } = 0.88;
    public int IdleTrackHeight { get; set; } = 2;
    public int TaskbarOffsetY { get; set; }
    public bool ShowTrackInIdle { get; set; } = true;
    public bool AlwaysOpaqueIdleTrack { get; set; }
    public bool ShowTrackInHover { get; set; }
    public bool EnableGlow { get; set; }

    // 3.2 Event States & Scaling
    public bool PastVisible { get; set; } = true;
    public string PastColor { get; set; } = "#FFE082";
    public double PastOpacity { get; set; } = 0.15;

    public bool UpcomingVisible { get; set; } = true;
    public string UpcomingColor { get; set; } = "#FFC107";
    public double UpcomingOpacity { get; set; } = 0.95;

    public bool ActiveVisible { get; set; } = true;
    public string ActiveColor { get; set; } = "#00E5FF";
    public double ActiveOpacity { get; set; } = 1.0;

    public int PreStartTriggerSec { get; set; } = 10;
    public bool ActiveShapeAccent { get; set; } = true;
    public bool ProportionalIdleInset { get; set; } = true;
    public bool StackOverlapsInHover { get; set; } = true;
    public IdleOverlapPriority IdleOverlapPriority { get; set; } = IdleOverlapPriority.ActiveUpcomingPast;

    // 3.3 Hourly Ticks & Labels (Hover)
    public bool ShowHourlyTicks { get; set; } = true;
    public bool Hierarchical6hTicks { get; set; } = true;
    public TickAlignment TickAlignment { get; set; } = TickAlignment.Center;
    public string TickColor { get; set; } = "#FFFFFF";
    public double TickOpacity { get; set; } = 0.24;
    public int TickBaseHeight { get; set; } = 8;
    public bool ShowHourLabels { get; set; }
    public int HourLabelStep { get; set; } = 1;

    // 3.4 Time Cursor, Hover & Cards
    public bool ShowTimeMarker { get; set; } = true;
    public string TimeMarkerColor { get; set; } = "#FFFFFF";
    public int TimeMarkerWidth { get; set; } = 2;
    public int HoverHeight { get; set; } = 48;
    public int HoverDelayMs { get; set; } = 200;
    public int LeaveDelayMs { get; set; } = 150;
    public double MinEventWidthPx { get; set; } = 3.0;
    public bool AvoidCuttingCardText { get; set; } = true;
    public bool EnableInspectorTooltip { get; set; } = true;

    // 3.5 Calendar Sources & System
    public string Language { get; set; } = LocalizationService.AutoLanguage;
    public List<CalendarSourceConfig> Calendars { get; set; } = new();
    public string TimeZoneId { get; set; } = "Local";
    public int SyncIntervalMinutes { get; set; } = 60;
    public bool AutostartEnabled { get; set; } = true;
    public FullscreenBehavior FullscreenBehavior { get; set; } = FullscreenBehavior.SendToBottomThenHide;

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Normalize();
        return cfg;
    }

    /// <summary>
    /// Ensures all collections, hex colors, enum bounds, and numeric ranges are valid.
    /// </summary>
    public void Normalize()
    {
        // Track & Taskbar
        if (!Enum.IsDefined(DisplayMode))
        {
            DisplayMode = MonitorDisplayMode.PrimaryOnly;
        }
        TaskbarColor = NormalizeHexColor(TaskbarColor, "#1C1F26");
        TrackOpacity = ClampDouble(TrackOpacity, 0.45, 0.0, 1.0);
        HoverBackgroundOpacity = ClampDouble(HoverBackgroundOpacity, 0.88, 0.0, 1.0);
        IdleTrackHeight = Math.Clamp(IdleTrackHeight, 1, 12);
        TaskbarOffsetY = Math.Clamp(TaskbarOffsetY, 0, 40);

        // Events & Scaling
        PastColor = NormalizeHexColor(PastColor, "#FFE082");
        PastOpacity = ClampDouble(PastOpacity, 0.15, 0.02, 1.0);

        UpcomingColor = NormalizeHexColor(UpcomingColor, "#FFC107");
        UpcomingOpacity = ClampDouble(UpcomingOpacity, 0.95, 0.05, 1.0);

        ActiveColor = NormalizeHexColor(ActiveColor, "#00E5FF");
        ActiveOpacity = ClampDouble(ActiveOpacity, 1.0, 0.10, 1.0);

        PreStartTriggerSec = Math.Clamp(PreStartTriggerSec, 0, 300);
        if (!Enum.IsDefined(IdleOverlapPriority))
        {
            IdleOverlapPriority = IdleOverlapPriority.ActiveUpcomingPast;
        }

        // Ticks & Labels
        if (!Enum.IsDefined(TickAlignment))
        {
            TickAlignment = TickAlignment.Center;
        }
        TickColor = NormalizeHexColor(TickColor, "#FFFFFF");
        TickOpacity = ClampDouble(TickOpacity, 0.24, 0.05, 1.0);
        TickBaseHeight = Math.Clamp(TickBaseHeight, 4, 24);
        if (HourLabelStep is not (1 or 3 or 6))
        {
            HourLabelStep = 1;
        }

        // Time Cursor, Hover & Cards
        TimeMarkerColor = NormalizeHexColor(TimeMarkerColor, "#FFFFFF");
        TimeMarkerWidth = Math.Clamp(TimeMarkerWidth, 1, 5);
        HoverHeight = Math.Clamp(HoverHeight, 32, 120);
        HoverDelayMs = Math.Clamp(HoverDelayMs, 0, 600);
        LeaveDelayMs = Math.Clamp(LeaveDelayMs, 0, 1000);
        MinEventWidthPx = ClampDouble(MinEventWidthPx, 3.0, 1.0, 20.0);

        // Calendars & System
        Language = LocalizationService.NormalizeLanguage(Language);
        Calendars ??= new List<CalendarSourceConfig>();
        for (int i = Calendars.Count - 1; i >= 0; i--)
        {
            if (Calendars[i] is null)
            {
                Calendars.RemoveAt(i);
                continue;
            }
            Calendars[i].Normalize();
        }

        if (string.IsNullOrWhiteSpace(TimeZoneId))
        {
            TimeZoneId = "Local";
        }

        SyncIntervalMinutes = Math.Clamp(SyncIntervalMinutes, 1, 1440);
        if (!Enum.IsDefined(FullscreenBehavior))
        {
            FullscreenBehavior = FullscreenBehavior.SendToBottomThenHide;
        }
    }

    public AppConfig Clone() => new()
    {
        DisplayMode = DisplayMode,
        MatchTaskbarColor = MatchTaskbarColor,
        TaskbarColor = TaskbarColor,
        TrackOpacity = TrackOpacity,
        HoverBackgroundOpacity = HoverBackgroundOpacity,
        IdleTrackHeight = IdleTrackHeight,
        TaskbarOffsetY = TaskbarOffsetY,
        ShowTrackInIdle = ShowTrackInIdle,
        AlwaysOpaqueIdleTrack = AlwaysOpaqueIdleTrack,
        ShowTrackInHover = ShowTrackInHover,
        EnableGlow = EnableGlow,

        PastVisible = PastVisible,
        PastColor = PastColor,
        PastOpacity = PastOpacity,

        UpcomingVisible = UpcomingVisible,
        UpcomingColor = UpcomingColor,
        UpcomingOpacity = UpcomingOpacity,

        ActiveVisible = ActiveVisible,
        ActiveColor = ActiveColor,
        ActiveOpacity = ActiveOpacity,

        PreStartTriggerSec = PreStartTriggerSec,
        ActiveShapeAccent = ActiveShapeAccent,
        ProportionalIdleInset = ProportionalIdleInset,
        StackOverlapsInHover = StackOverlapsInHover,
        IdleOverlapPriority = IdleOverlapPriority,

        ShowHourlyTicks = ShowHourlyTicks,
        Hierarchical6hTicks = Hierarchical6hTicks,
        TickAlignment = TickAlignment,
        TickColor = TickColor,
        TickOpacity = TickOpacity,
        TickBaseHeight = TickBaseHeight,
        ShowHourLabels = ShowHourLabels,
        HourLabelStep = HourLabelStep,

        ShowTimeMarker = ShowTimeMarker,
        TimeMarkerColor = TimeMarkerColor,
        TimeMarkerWidth = TimeMarkerWidth,
        HoverHeight = HoverHeight,
        HoverDelayMs = HoverDelayMs,
        LeaveDelayMs = LeaveDelayMs,
        MinEventWidthPx = MinEventWidthPx,
        AvoidCuttingCardText = AvoidCuttingCardText,
        EnableInspectorTooltip = EnableInspectorTooltip,

        Language = Language,
        Calendars = Calendars.Select(c => c.Clone()).ToList(),
        TimeZoneId = TimeZoneId,
        SyncIntervalMinutes = SyncIntervalMinutes,
        AutostartEnabled = AutostartEnabled,
        FullscreenBehavior = FullscreenBehavior
    };

    /// <summary>
    /// Resolves <see cref="TimeZoneId"/> ("Local", Windows, or IANA identifiers), falling back to <see cref="TimeZoneInfo.Local"/>.
    /// </summary>
    public TimeZoneInfo ResolveTimeZone() => ResolveTimeZone(TimeZoneId);

    public static TimeZoneInfo ResolveTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || string.Equals(id.Trim(), "Local", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Local;
        }

        string trimmed = id.Trim();
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(trimmed);
        }
        catch (TimeZoneNotFoundException)
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out string? winId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(winId);
                }
                catch
                {
                    // Fall through to local
                }
            }
        }
        catch (InvalidTimeZoneException)
        {
            // Fall through to local
        }

        return TimeZoneInfo.Local;
    }

    public static bool IsValidHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string s = hex.Trim();
        if (!s.StartsWith('#'))
        {
            return false;
        }

        string digits = s[1..];
        if (digits.Length != 6 && digits.Length != 8)
        {
            return false;
        }

        return uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
    }

    public static string NormalizeHexColor(string? hex, string fallbackHex)
    {
        return IsValidHexColor(hex) ? hex!.Trim().ToUpperInvariant() : fallbackHex;
    }

    private static double ClampDouble(double value, double fallback, double min, double max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return fallback;
        }

        return Math.Clamp(value, min, max);
    }
}
