using System.Globalization;

namespace TaskbarTimeline.Models;

public enum EventState
{
    Past,
    Upcoming,
    Active
}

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

    public EventState UpdateState(DateTimeOffset now, int preStartTriggerSeconds)
    {
        State = ComputeState(now, preStartTriggerSeconds);
        return State;
    }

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

    public string TimeRangeLabel(TimeZoneInfo tz)
    {
        DateTimeOffset startLocal = TimeZoneInfo.ConvertTime(Start, tz);
        DateTimeOffset endLocal = TimeZoneInfo.ConvertTime(End, tz);
        return string.Create(CultureInfo.InvariantCulture, $"{startLocal:HH:mm}\u2013{endLocal:HH:mm}");
    }
}
