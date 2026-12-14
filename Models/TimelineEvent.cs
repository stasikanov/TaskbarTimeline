using System.Globalization;

namespace TaskbarTimeline.Models;

public enum EventState
{
    Past,
    Upcoming,
    Active
}

/// <summary>
/// Represents a concrete calendar event instance projected onto the 24-hour timeline.
/// </summary>
public sealed class TimelineEvent
{
    public string Uid { get; set; } = string.Empty;
    public string CalendarId { get; set; } = string.Empty;
    public string CalendarName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public string? CustomUpcomingColorHex { get; set; }
    public EventState State { get; set; } = EventState.Upcoming;

    /// <summary>
    /// Computes the event state relative to <paramref name="now"/> and <paramref name="preStartTriggerSeconds"/>.
    /// </summary>
    public EventState ComputeState(DateTimeOffset now, int preStartTriggerSeconds)
    {
        int clampedPreStart = Math.Max(0, preStartTriggerSeconds);
        if (now >= End)
        {
            return EventState.Past;
        }

        if (now >= Start.AddSeconds(-clampedPreStart) && now < End)
        {
            return EventState.Active;
        }

        return EventState.Upcoming;
    }

    /// <summary>
    /// Updates <see cref="State"/> in place and returns the new state.
    /// </summary>
    public EventState UpdateState(DateTimeOffset now, int preStartTriggerSeconds)
    {
        State = ComputeState(now, preStartTriggerSeconds);
        return State;
    }

    /// <summary>
    /// Maps the event's [Start, End] interval onto [0.0, 1.0] for the specified civil date in <paramref name="tz"/>.
    /// Events crossing midnight are clamped cleanly to [0.0, 1.0].
    /// </summary>
    public (double StartFrac, double EndFrac) GetDayFractionRange(DateTime civilDateInTargetTz, TimeZoneInfo tz)
    {
        DateTime dayStartLocal = DateTime.SpecifyKind(civilDateInTargetTz.Date, DateTimeKind.Unspecified);
        DateTime dayEndLocal = dayStartLocal.AddDays(1);

        DateTimeOffset dayStart = new(dayStartLocal, tz.GetUtcOffset(dayStartLocal));
        DateTimeOffset dayEnd = new(dayEndLocal, tz.GetUtcOffset(dayEndLocal));

        double totalDaySeconds = (dayEnd - dayStart).TotalSeconds;
        if (totalDaySeconds <= 0)
        {
            totalDaySeconds = 86400.0;
        }

        double startSec = (Start - dayStart).TotalSeconds;
        double endSec = (End - dayStart).TotalSeconds;

        double startFrac = Math.Clamp(startSec / totalDaySeconds, 0.0, 1.0);
        double endFrac = Math.Clamp(endSec / totalDaySeconds, 0.0, 1.0);
        if (endFrac < startFrac)
        {
            endFrac = startFrac;
        }

        return (startFrac, endFrac);
    }

    /// <summary>
    /// Formats the event time range as HH:mm–HH:mm in <paramref name="tz"/>.
    /// </summary>
    public string TimeRangeLabel(TimeZoneInfo tz)
    {
        DateTimeOffset startLocal = TimeZoneInfo.ConvertTime(Start, tz);
        DateTimeOffset endLocal = TimeZoneInfo.ConvertTime(End, tz);
        return string.Create(CultureInfo.InvariantCulture, $"{startLocal:HH:mm}\u2013{endLocal:HH:mm}");
    }
}
