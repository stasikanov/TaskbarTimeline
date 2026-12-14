using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TaskbarTimeline.Models;

namespace TaskbarTimeline.Services;

public static partial class IcsParser
{
    private sealed class RawVEvent
    {
        public string Uid { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string? Status { get; set; }
        public IcsDateTime? DtStart { get; set; }
        public IcsDateTime? DtEnd { get; set; }
        public TimeSpan? Duration { get; set; }
        public string? RRule { get; set; }
        public List<IcsDateTime> ExDates { get; } = new();
        public IcsDateTime? RecurrenceId { get; set; }
    }

    private sealed record IcsDateTime(
        DateTime LocalDateTime,
        bool IsDateOnly,
        bool IsUtc,
        TimeZoneInfo? ExplicitTimeZone,
        TimeSpan? FallbackOffset)
    {
        public DateTimeOffset ToDateTimeOffset(TimeZoneInfo floatingFallbackTz)
        {
            if (IsUtc)
            {
                return new DateTimeOffset(DateTime.SpecifyKind(LocalDateTime, DateTimeKind.Utc));
            }

            if (ExplicitTimeZone is not null)
            {
                return ConvertWallTimeToOffset(LocalDateTime, ExplicitTimeZone);
            }

            if (FallbackOffset.HasValue)
            {
                return new DateTimeOffset(DateTime.SpecifyKind(LocalDateTime, DateTimeKind.Unspecified), FallbackOffset.Value);
            }

            return ConvertWallTimeToOffset(LocalDateTime, floatingFallbackTz);
        }

        public TimeZoneInfo ResolveEffectiveTimeZone(TimeZoneInfo floatingFallbackTz)
        {
            if (IsUtc)
            {
                return TimeZoneInfo.Utc;
            }

            if (ExplicitTimeZone is not null)
            {
                return ExplicitTimeZone;
            }

            if (FallbackOffset.HasValue)
            {
                return TimeZoneInfo.CreateCustomTimeZone("VTIMEZONE_FALLBACK", FallbackOffset.Value, "VTIMEZONE", "VTIMEZONE");
            }

            return floatingFallbackTz;
        }
    }

    private sealed class VTimeZoneInfo
    {
        public TimeSpan? StandardOffset { get; set; }
        public TimeSpan? DaylightOffset { get; set; }
        public TimeSpan? EffectiveOffset => StandardOffset ?? DaylightOffset;
    }

    private sealed record RRuleSpec(
        string Freq,
        int Interval,
        int? Count,
        IcsDateTime? Until,
        List<ByDayItem> ByDay,
        List<int> ByMonthDay,
        List<int> ByMonth,
        DayOfWeek Wkst);

    private sealed record ByDayItem(int? Ordinal, DayOfWeek Day);

    private enum ComponentKind
    {
        Other,
        VCalendar,
        VEvent,
        VAlarm,
        VTimeZone,
        Standard,
        Daylight
    }

    public static List<TimelineEvent> ParseEventsForDate(
        string icsContent,
        string calendarId,
        string? customUpcomingColorHex,
        DateTime civilDateInTargetTz,
        TimeZoneInfo targetTimeZone,
        string calendarName = "")
    {
        if (string.IsNullOrWhiteSpace(icsContent))
        {
            return new List<TimelineEvent>();
        }

        List<string> lines = UnfoldLines(icsContent);
        var timeZones = new Dictionary<string, VTimeZoneInfo>(StringComparer.OrdinalIgnoreCase);
        var rawEvents = new List<RawVEvent>();

        var stack = new Stack<ComponentKind>();
        RawVEvent? currentEvent = null;
        string? currentTzId = null;
        VTimeZoneInfo? currentTzInfo = null;

        foreach (string rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            if (!TrySplitContentLine(rawLine, out string name, out Dictionary<string, string> parameters, out string value))
            {
                continue;
            }

            if (name.Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                string comp = value.Trim().ToUpperInvariant();
                switch (comp)
                {
                    case "VCALENDAR":
                        stack.Push(ComponentKind.VCalendar);
                        break;
                    case "VEVENT":
                        stack.Push(ComponentKind.VEvent);
                        currentEvent = new RawVEvent();
                        break;
                    case "VALARM":
                        stack.Push(ComponentKind.VAlarm);
                        break;
                    case "VTIMEZONE":
                        stack.Push(ComponentKind.VTimeZone);
                        currentTzId = null;
                        currentTzInfo = new VTimeZoneInfo();
                        break;
                    case "STANDARD":
                        stack.Push(ComponentKind.Standard);
                        break;
                    case "DAYLIGHT":
                        stack.Push(ComponentKind.Daylight);
                        break;
                    default:
                        stack.Push(ComponentKind.Other);
                        break;
                }
                continue;
            }

            if (name.Equals("END", StringComparison.OrdinalIgnoreCase))
            {
                if (stack.Count > 0)
                {
                    ComponentKind ended = stack.Pop();
                    if (ended == ComponentKind.VEvent && currentEvent is not null)
                    {
                        rawEvents.Add(currentEvent);
                        currentEvent = null;
                    }
                    else if (ended == ComponentKind.VTimeZone)
                    {
                        if (!string.IsNullOrWhiteSpace(currentTzId) && currentTzInfo is not null)
                        {
                            timeZones[currentTzId] = currentTzInfo;
                        }
                        currentTzId = null;
                        currentTzInfo = null;
                    }
                }
                continue;
            }

            if (stack.Count == 0)
            {
                continue;
            }

            ComponentKind currentComp = stack.Peek();

            if (currentComp == ComponentKind.VAlarm)
            {
                continue;
            }

            if (currentComp == ComponentKind.VTimeZone)
            {
                if (name.Equals("TZID", StringComparison.OrdinalIgnoreCase))
                {
                    currentTzId = StripQuotes(value.Trim());
                }
                continue;
            }

            if ((currentComp == ComponentKind.Standard || currentComp == ComponentKind.Daylight) && currentTzInfo is not null)
            {
                if (name.Equals("TZOFFSETTO", StringComparison.OrdinalIgnoreCase) && TryParseUtcOffset(value, out TimeSpan offset))
                {
                    if (currentComp == ComponentKind.Standard)
                    {
                        currentTzInfo.StandardOffset ??= offset;
                    }
                    else
                    {
                        currentTzInfo.DaylightOffset ??= offset;
                    }
                }
                continue;
            }

            if (currentComp != ComponentKind.VEvent || currentEvent is null)
            {
                continue;
            }

            switch (name.ToUpperInvariant())
            {
                case "UID":
                    currentEvent.Uid = value.Trim();
                    break;
                case "SUMMARY":
                    currentEvent.Summary = UnescapeText(value);
                    break;
                case "STATUS":
                    currentEvent.Status = value.Trim().ToUpperInvariant();
                    break;
                case "DTSTART":
                    currentEvent.DtStart = ParseIcsDateTime(value, parameters, timeZones);
                    break;
                case "DTEND":
                    currentEvent.DtEnd = ParseIcsDateTime(value, parameters, timeZones);
                    break;
                case "DURATION":
                    if (TryParseDuration(value, out TimeSpan dur))
                    {
                        currentEvent.Duration = dur;
                    }
                    break;
                case "RRULE":
                    currentEvent.RRule = value.Trim();
                    break;
                case "EXDATE":
                    foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        IcsDateTime? ex = ParseIcsDateTime(part, parameters, timeZones);
                        if (ex is not null)
                        {
                            currentEvent.ExDates.Add(ex);
                        }
                    }
                    break;
                case "RECURRENCE-ID":
                    currentEvent.RecurrenceId = ParseIcsDateTime(value, parameters, timeZones);
                    break;
            }
        }

        return BuildTimelineEvents(rawEvents, calendarId, calendarName, customUpcomingColorHex, civilDateInTargetTz, targetTimeZone);
    }

    private static List<TimelineEvent> BuildTimelineEvents(
        List<RawVEvent> rawEvents,
        string calendarId,
        string calendarName,
        string? customUpcomingColorHex,
        DateTime civilDateInTargetTz,
        TimeZoneInfo targetTimeZone)
    {
        DateTime dayStartLocal = DateTime.SpecifyKind(civilDateInTargetTz.Date, DateTimeKind.Unspecified);
        DateTime dayEndLocal = dayStartLocal.AddDays(1);
        DateTimeOffset dayStart = ConvertWallTimeToOffset(dayStartLocal, targetTimeZone);
        DateTimeOffset dayEnd = ConvertWallTimeToOffset(dayEndLocal, targetTimeZone);

        DateTimeOffset expansionWindowStart = dayStart.AddHours(-24);
        DateTimeOffset expansionWindowEnd = dayEnd;

        var overridesByUid = new Dictionary<string, Dictionary<long, RawVEvent>>(StringComparer.Ordinal);
        var masters = new List<RawVEvent>();

        foreach (RawVEvent ev in rawEvents)
        {
            if (ev.DtStart is null)
            {
                continue;
            }

            if (ev.RecurrenceId is not null && !string.IsNullOrEmpty(ev.Uid))
            {
                DateTimeOffset recInstant = ev.RecurrenceId.ToDateTimeOffset(targetTimeZone);
                if (!overridesByUid.TryGetValue(ev.Uid, out Dictionary<long, RawVEvent>? map))
                {
                    map = new Dictionary<long, RawVEvent>();
                    overridesByUid[ev.Uid] = map;
                }
                map[recInstant.UtcTicks] = ev;
            }
            else
            {
                masters.Add(ev);
            }
        }

        var results = new List<TimelineEvent>();

        foreach (RawVEvent ev in masters)
        {
            if (ev.DtStart is null)
            {
                continue;
            }

            if (string.Equals(ev.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ev.DtStart.IsDateOnly)
            {
                continue;
            }

            DateTimeOffset masterStart = ev.DtStart.ToDateTimeOffset(targetTimeZone);
            TimeSpan duration = ResolveDuration(ev, masterStart, targetTimeZone);
            if (duration >= TimeSpan.FromHours(24))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(ev.RRule))
            {
                DateTimeOffset end = masterStart + duration;
                if (end > dayStart && masterStart < dayEnd)
                {
                    results.Add(CreateTimelineEvent(ev, calendarId, calendarName, customUpcomingColorHex, masterStart, end));
                }
                continue;
            }

            if (!TryParseRRule(ev.RRule, ev.DtStart, targetTimeZone, out RRuleSpec? rule) || rule is null)
            {
                DateTimeOffset end = masterStart + duration;
                if (end > dayStart && masterStart < dayEnd)
                {
                    results.Add(CreateTimelineEvent(ev, calendarId, calendarName, customUpcomingColorHex, masterStart, end));
                }
                continue;
            }

            var exDateUtcTicks = new HashSet<long>();
            var exDateOnlyDates = new HashSet<DateTime>();
            foreach (IcsDateTime ex in ev.ExDates)
            {
                if (ex.IsDateOnly)
                {
                    exDateOnlyDates.Add(ex.LocalDateTime.Date);
                }
                else
                {
                    exDateUtcTicks.Add(ex.ToDateTimeOffset(targetTimeZone).UtcTicks);
                }
            }

            overridesByUid.TryGetValue(ev.Uid, out Dictionary<long, RawVEvent>? uidOverrides);
            var consumedOverrideTicks = new HashSet<long>();

            TimeZoneInfo sourceTz = ev.DtStart.ResolveEffectiveTimeZone(targetTimeZone);
            foreach (DateTime occLocal in ExpandOccurrences(ev.DtStart.LocalDateTime, sourceTz, rule, expansionWindowEnd, targetTimeZone))
            {
                DateTimeOffset occStart = ConvertWallTimeToOffset(occLocal, sourceTz);

                if (exDateUtcTicks.Contains(occStart.UtcTicks) || exDateOnlyDates.Contains(occLocal.Date))
                {
                    continue;
                }

                if (uidOverrides is not null && uidOverrides.TryGetValue(occStart.UtcTicks, out RawVEvent? ov))
                {
                    consumedOverrideTicks.Add(occStart.UtcTicks);
                    AddOverrideIfVisible(ov, calendarId, calendarName, customUpcomingColorHex, duration, dayStart, dayEnd, targetTimeZone, results);
                    continue;
                }

                DateTimeOffset occEnd = occStart + duration;
                if (occEnd > dayStart && occStart < dayEnd)
                {
                    results.Add(CreateTimelineEvent(ev, calendarId, calendarName, customUpcomingColorHex, occStart, occEnd));
                }
            }

            if (uidOverrides is not null)
            {
                foreach ((long keyTicks, RawVEvent ov) in uidOverrides)
                {
                    if (consumedOverrideTicks.Contains(keyTicks))
                    {
                        continue;
                    }

                    AddOverrideIfVisible(ov, calendarId, calendarName, customUpcomingColorHex, duration, dayStart, dayEnd, targetTimeZone, results);
                }
            }
        }

        var masterUids = new HashSet<string>(masters.Select(m => m.Uid).Where(u => !string.IsNullOrEmpty(u)), StringComparer.Ordinal);
        foreach ((string uid, Dictionary<long, RawVEvent> map) in overridesByUid)
        {
            if (masterUids.Contains(uid))
            {
                continue;
            }

            foreach (RawVEvent ov in map.Values)
            {
                AddOverrideIfVisible(ov, calendarId, calendarName, customUpcomingColorHex, TimeSpan.Zero, dayStart, dayEnd, targetTimeZone, results);
            }
        }

        results.Sort((a, b) =>
        {
            int cmp = a.Start.CompareTo(b.Start);
            if (cmp != 0) return cmp;
            cmp = a.End.CompareTo(b.End);
            if (cmp != 0) return cmp;
            return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        });

        return results;
    }

    private static void AddOverrideIfVisible(
        RawVEvent ov,
        string calendarId,
        string calendarName,
        string? customUpcomingColorHex,
        TimeSpan fallbackDuration,
        DateTimeOffset dayStart,
        DateTimeOffset dayEnd,
        TimeZoneInfo targetTimeZone,
        List<TimelineEvent> results)
    {
        if (ov.DtStart is null || ov.DtStart.IsDateOnly)
        {
            return;
        }

        if (string.Equals(ov.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DateTimeOffset start = ov.DtStart.ToDateTimeOffset(targetTimeZone);
        TimeSpan ovDur = ResolveDuration(ov, start, targetTimeZone);
        if (ovDur == TimeSpan.Zero && ov.DtEnd is null && ov.Duration is null)
        {
            ovDur = fallbackDuration;
        }

        if (ovDur >= TimeSpan.FromHours(24))
        {
            return;
        }

        DateTimeOffset end = start + ovDur;
        if (end > dayStart && start < dayEnd)
        {
            results.Add(CreateTimelineEvent(ov, calendarId, calendarName, customUpcomingColorHex, start, end));
        }
    }

    private static TimelineEvent CreateTimelineEvent(
        RawVEvent ev,
        string calendarId,
        string calendarName,
        string? customUpcomingColorHex,
        DateTimeOffset start,
        DateTimeOffset end) => new()
        {
            Uid = ev.Uid,
            CalendarId = calendarId,
            CalendarName = calendarName,
            Title = string.IsNullOrWhiteSpace(ev.Summary) ? LocalizationService.Get("UntitledEvent") : ev.Summary.Trim(),
            Start = start,
            End = end,
            CustomUpcomingColorHex = customUpcomingColorHex
        };

    private static TimeSpan ResolveDuration(RawVEvent ev, DateTimeOffset start, TimeZoneInfo targetTimeZone)
    {
        if (ev.DtEnd is not null)
        {
            DateTimeOffset end = ev.DtEnd.ToDateTimeOffset(targetTimeZone);
            return end > start ? end - start : TimeSpan.Zero;
        }

        if (ev.Duration.HasValue && ev.Duration.Value > TimeSpan.Zero)
        {
            return ev.Duration.Value;
        }

        return TimeSpan.Zero;
    }

    private static IEnumerable<DateTime> ExpandOccurrences(
        DateTime dtStartLocal,
        TimeZoneInfo sourceTz,
        RRuleSpec rule,
        DateTimeOffset windowEnd,
        TimeZoneInfo targetTimeZone)
    {
        DateTimeOffset? untilOffset = rule.Until?.ToDateTimeOffset(sourceTz);
        int yielded = 0;
        const int maxSafetyIterations = 50000;
        int iterations = 0;

        bool CheckBounds(DateTime candidateLocal, out bool stopCompletely)
        {
            stopCompletely = false;
            if (candidateLocal < dtStartLocal)
            {
                return false;
            }

            DateTimeOffset candidateOffset = ConvertWallTimeToOffset(candidateLocal, sourceTz);
            if (untilOffset.HasValue && candidateOffset > untilOffset.Value)
            {
                stopCompletely = true;
                return false;
            }

            if (candidateOffset >= windowEnd)
            {
                stopCompletely = true;
                return false;
            }

            return true;
        }

        switch (rule.Freq)
        {
            case "DAILY":
            {
                DateTime currentDate = dtStartLocal.Date;
                while (iterations++ < maxSafetyIterations)
                {
                    DateTime candidate = currentDate + dtStartLocal.TimeOfDay;
                    if (!CheckBounds(candidate, out bool stop))
                    {
                        if (stop) yield break;
                    }
                    else if (MatchesDailyFilters(currentDate, rule))
                    {
                        yielded++;
                        yield return candidate;
                        if (rule.Count.HasValue && yielded >= rule.Count.Value) yield break;
                    }
                    currentDate = currentDate.AddDays(rule.Interval);
                }
                break;
            }

            case "WEEKLY":
            {
                DateTime weekStart = GetWeekStart(dtStartLocal.Date, rule.Wkst);
                var daysOfWeek = rule.ByDay.Count > 0
                    ? rule.ByDay.Select(b => b.Day).Distinct().ToHashSet()
                    : new HashSet<DayOfWeek> { dtStartLocal.DayOfWeek };

                while (iterations++ < maxSafetyIterations)
                {
                    for (int d = 0; d < 7; d++)
                    {
                        DateTime date = weekStart.AddDays(d);
                        if (!daysOfWeek.Contains(date.DayOfWeek))
                        {
                            continue;
                        }

                        if (rule.ByMonth.Count > 0 && !rule.ByMonth.Contains(date.Month))
                        {
                            continue;
                        }

                        if (rule.ByMonthDay.Count > 0 && !MatchesByMonthDay(date, rule.ByMonthDay))
                        {
                            continue;
                        }

                        DateTime candidate = date + dtStartLocal.TimeOfDay;
                        if (candidate < dtStartLocal)
                        {
                            continue;
                        }

                        if (!CheckBounds(candidate, out bool stop))
                        {
                            if (stop) yield break;
                            continue;
                        }

                        yielded++;
                        yield return candidate;
                        if (rule.Count.HasValue && yielded >= rule.Count.Value) yield break;
                    }

                    weekStart = weekStart.AddDays(7 * rule.Interval);
                }
                break;
            }

            case "MONTHLY":
            {
                DateTime monthCursor = new(dtStartLocal.Year, dtStartLocal.Month, 1);
                while (iterations++ < maxSafetyIterations)
                {
                    if (rule.ByMonth.Count == 0 || rule.ByMonth.Contains(monthCursor.Month))
                    {
                        foreach (DateTime date in GetMatchingDatesInMonth(monthCursor.Year, monthCursor.Month, dtStartLocal.Day, rule))
                        {
                            DateTime candidate = date + dtStartLocal.TimeOfDay;
                            if (candidate < dtStartLocal)
                            {
                                continue;
                            }

                            if (!CheckBounds(candidate, out bool stop))
                            {
                                if (stop) yield break;
                                continue;
                            }

                            yielded++;
                            yield return candidate;
                            if (rule.Count.HasValue && yielded >= rule.Count.Value) yield break;
                        }
                    }

                    if (ConvertWallTimeToOffset(monthCursor, sourceTz) >= windowEnd)
                    {
                        yield break;
                    }

                    monthCursor = monthCursor.AddMonths(rule.Interval);
                }
                break;
            }

            case "YEARLY":
            {
                int year = dtStartLocal.Year;
                while (iterations++ < maxSafetyIterations)
                {
                    if (year > 9999)
                    {
                        yield break;
                    }

                    DateTime yearStart = new(year, 1, 1);
                    if (ConvertWallTimeToOffset(yearStart, sourceTz) >= windowEnd)
                    {
                        yield break;
                    }

                    foreach (DateTime date in GetMatchingDatesInYear(year, dtStartLocal, rule))
                    {
                        DateTime candidate = date + dtStartLocal.TimeOfDay;
                        if (candidate < dtStartLocal)
                        {
                            continue;
                        }

                        if (!CheckBounds(candidate, out bool stop))
                        {
                            if (stop) yield break;
                            continue;
                        }

                        yielded++;
                        yield return candidate;
                        if (rule.Count.HasValue && yielded >= rule.Count.Value) yield break;
                    }

                    year += rule.Interval;
                }
                break;
            }
        }
    }

    private static bool MatchesDailyFilters(DateTime date, RRuleSpec rule)
    {
        if (rule.ByMonth.Count > 0 && !rule.ByMonth.Contains(date.Month))
        {
            return false;
        }

        if (rule.ByMonthDay.Count > 0 && !MatchesByMonthDay(date, rule.ByMonthDay))
        {
            return false;
        }

        if (rule.ByDay.Count > 0 && rule.ByDay.All(b => b.Day != date.DayOfWeek))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesByMonthDay(DateTime date, List<int> byMonthDay)
    {
        int daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        foreach (int md in byMonthDay)
        {
            int targetDay = md > 0 ? md : daysInMonth + 1 + md;
            if (targetDay == date.Day)
            {
                return true;
            }
        }
        return false;
    }

    private static DateTime GetWeekStart(DateTime date, DayOfWeek weekStart)
    {
        int diff = (7 + (date.DayOfWeek - weekStart)) % 7;
        return date.AddDays(-diff);
    }

    private static IEnumerable<DateTime> GetMatchingDatesInMonth(int year, int month, int defaultDay, RRuleSpec rule)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);

        if (rule.ByDay.Count == 0 && rule.ByMonthDay.Count == 0)
        {
            if (defaultDay <= daysInMonth)
            {
                yield return new DateTime(year, month, defaultDay);
            }
            yield break;
        }

        SortedSet<int>? daySet = null;
        if (rule.ByMonthDay.Count > 0)
        {
            daySet = new SortedSet<int>();
            foreach (int md in rule.ByMonthDay)
            {
                int resolved = md > 0 ? md : daysInMonth + 1 + md;
                if (resolved >= 1 && resolved <= daysInMonth)
                {
                    daySet.Add(resolved);
                }
            }
        }

        SortedSet<int>? byDaySet = null;
        if (rule.ByDay.Count > 0)
        {
            byDaySet = new SortedSet<int>();
            foreach (ByDayItem item in rule.ByDay)
            {
                var matchingDays = new List<int>();
                for (int d = 1; d <= daysInMonth; d++)
                {
                    if (new DateTime(year, month, d).DayOfWeek == item.Day)
                    {
                        matchingDays.Add(d);
                    }
                }

                if (!item.Ordinal.HasValue)
                {
                    foreach (int d in matchingDays)
                    {
                        byDaySet.Add(d);
                    }
                }
                else
                {
                    int ord = item.Ordinal.Value;
                    int idx = ord > 0 ? ord - 1 : matchingDays.Count + ord;
                    if (idx >= 0 && idx < matchingDays.Count)
                    {
                        byDaySet.Add(matchingDays[idx]);
                    }
                }
            }
        }

        IEnumerable<int> finalDays;
        if (daySet is not null && byDaySet is not null)
        {
            finalDays = daySet.Intersect(byDaySet);
        }
        else
        {
            finalDays = daySet ?? byDaySet!;
        }

        foreach (int d in finalDays.OrderBy(x => x))
        {
            yield return new DateTime(year, month, d);
        }
    }

    private static IEnumerable<DateTime> GetMatchingDatesInYear(int year, DateTime dtStartLocal, RRuleSpec rule)
    {
        if (rule.ByMonth.Count > 0)
        {
            foreach (int month in rule.ByMonth.Where(m => m is >= 1 and <= 12).Distinct().OrderBy(m => m))
            {
                foreach (DateTime date in GetMatchingDatesInMonth(year, month, dtStartLocal.Day, rule))
                {
                    yield return date;
                }
            }
            yield break;
        }

        if (rule.ByDay.Count > 0)
        {
            var matched = new SortedSet<DateTime>();
            DateTime startOfYear = new(year, 1, 1);
            int daysInYear = DateTime.IsLeapYear(year) ? 366 : 365;

            foreach (ByDayItem item in rule.ByDay)
            {
                var all = new List<DateTime>();
                for (int i = 0; i < daysInYear; i++)
                {
                    DateTime d = startOfYear.AddDays(i);
                    if (d.DayOfWeek == item.Day)
                    {
                        all.Add(d);
                    }
                }

                if (!item.Ordinal.HasValue)
                {
                    foreach (DateTime d in all)
                    {
                        if (rule.ByMonthDay.Count == 0 || MatchesByMonthDay(d, rule.ByMonthDay))
                        {
                            matched.Add(d);
                        }
                    }
                }
                else
                {
                    int ord = item.Ordinal.Value;
                    int idx = ord > 0 ? ord - 1 : all.Count + ord;
                    if (idx >= 0 && idx < all.Count)
                    {
                        DateTime d = all[idx];
                        if (rule.ByMonthDay.Count == 0 || MatchesByMonthDay(d, rule.ByMonthDay))
                        {
                            matched.Add(d);
                        }
                    }
                }
            }

            foreach (DateTime d in matched)
            {
                yield return d;
            }
            yield break;
        }

        foreach (DateTime d in GetMatchingDatesInMonth(year, dtStartLocal.Month, dtStartLocal.Day, rule))
        {
            yield return d;
        }
    }

    private static bool TryParseRRule(string rruleText, IcsDateTime dtStart, TimeZoneInfo targetTimeZone, out RRuleSpec? spec)
    {
        spec = null;
        string? freq = null;
        int interval = 1;
        int? count = null;
        IcsDateTime? until = null;
        var byDay = new List<ByDayItem>();
        var byMonthDay = new List<int>();
        var byMonth = new List<int>();
        DayOfWeek wkst = DayOfWeek.Monday;

        foreach (string part in rruleText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
            {
                continue;
            }

            string key = part[..eq].Trim().ToUpperInvariant();
            string val = part[(eq + 1)..].Trim();

            switch (key)
            {
                case "FREQ":
                    freq = val.ToUpperInvariant();
                    break;
                case "INTERVAL":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedInt) && parsedInt >= 1)
                    {
                        interval = parsedInt;
                    }
                    break;
                case "COUNT":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCount) && parsedCount >= 1)
                    {
                        count = parsedCount;
                    }
                    break;
                case "UNTIL":
                    until = ParseIcsDateTime(val, new Dictionary<string, string>(), new Dictionary<string, VTimeZoneInfo>());
                    if (until is not null && until.IsDateOnly)
                    {
                        until = until with
                        {
                            LocalDateTime = until.LocalDateTime.Date.AddDays(1).AddTicks(-1),
                            ExplicitTimeZone = dtStart.ResolveEffectiveTimeZone(targetTimeZone)
                        };
                    }
                    break;
                case "BYDAY":
                    foreach (string dayToken in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (TryParseByDay(dayToken, out ByDayItem? item) && item is not null)
                        {
                            byDay.Add(item);
                        }
                    }
                    break;
                case "BYMONTHDAY":
                    foreach (string mdToken in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (int.TryParse(mdToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int md) && md != 0 && md is >= -31 and <= 31)
                        {
                            byMonthDay.Add(md);
                        }
                    }
                    break;
                case "BYMONTH":
                    foreach (string mToken in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (int.TryParse(mToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) && m is >= 1 and <= 12)
                        {
                            byMonth.Add(m);
                        }
                    }
                    break;
                case "WKST":
                    if (TryParseDayOfWeek(val, out DayOfWeek parsedWkst))
                    {
                        wkst = parsedWkst;
                    }
                    break;
            }
        }

        if (freq is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"))
        {
            return false;
        }

        spec = new RRuleSpec(freq, interval, count, until, byDay, byMonthDay, byMonth, wkst);
        return true;
    }

    private static bool TryParseByDay(string token, out ByDayItem? item)
    {
        item = null;
        string s = token.Trim().ToUpperInvariant();
        if (s.Length < 2)
        {
            return false;
        }

        string dowStr = s[^2..];
        if (!TryParseDayOfWeek(dowStr, out DayOfWeek dow))
        {
            return false;
        }

        int? ordinal = null;
        if (s.Length > 2)
        {
            string ordStr = s[..^2];
            if (!int.TryParse(ordStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ord) || ord == 0)
            {
                return false;
            }
            ordinal = ord;
        }

        item = new ByDayItem(ordinal, dow);
        return true;
    }

    private static bool TryParseDayOfWeek(string code, out DayOfWeek dow)
    {
        switch (code.Trim().ToUpperInvariant())
        {
            case "SU": dow = DayOfWeek.Sunday; return true;
            case "MO": dow = DayOfWeek.Monday; return true;
            case "TU": dow = DayOfWeek.Tuesday; return true;
            case "WE": dow = DayOfWeek.Wednesday; return true;
            case "TH": dow = DayOfWeek.Thursday; return true;
            case "FR": dow = DayOfWeek.Friday; return true;
            case "SA": dow = DayOfWeek.Saturday; return true;
            default: dow = DayOfWeek.Monday; return false;
        }
    }

    private static IcsDateTime? ParseIcsDateTime(
        string rawValue,
        Dictionary<string, string> parameters,
        Dictionary<string, VTimeZoneInfo> vTimeZones)
    {
        string s = rawValue.Trim();
        if (string.IsNullOrEmpty(s))
        {
            return null;
        }

        bool isDateOnly = parameters.TryGetValue("VALUE", out string? valueParam)
                          && string.Equals(valueParam, "DATE", StringComparison.OrdinalIgnoreCase);

        TimeZoneInfo? explicitTz = null;
        TimeSpan? fallbackOffset = null;
        if (parameters.TryGetValue("TZID", out string? rawTzid) && !string.IsNullOrWhiteSpace(rawTzid))
        {
            string tzid = StripQuotes(rawTzid.Trim());
            explicitTz = TryResolveExplicitTimeZone(tzid);
            if (explicitTz is null && vTimeZones.TryGetValue(tzid, out VTimeZoneInfo? vtz))
            {
                fallbackOffset = vtz.EffectiveOffset;
            }
        }

        bool isUtc = s.EndsWith('Z') || s.EndsWith('z');
        if (isUtc)
        {
            s = s[..^1];
        }

        if (s.Length == 8 && DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateOnly))
        {
            return new IcsDateTime(DateTime.SpecifyKind(dateOnly, DateTimeKind.Unspecified), IsDateOnly: true, isUtc, explicitTz, fallbackOffset);
        }

        if (DateTime.TryParseExact(s, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
        {
            return new IcsDateTime(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), isDateOnly, isUtc, explicitTz, fallbackOffset);
        }

        if (DateTime.TryParseExact(s, "yyyyMMdd'T'HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dtNoSec))
        {
            return new IcsDateTime(DateTime.SpecifyKind(dtNoSec, DateTimeKind.Unspecified), isDateOnly, isUtc, explicitTz, fallbackOffset);
        }

        return null;
    }

    private static TimeZoneInfo? TryResolveExplicitTimeZone(string tzid)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(tzid);
        }
        catch
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(tzid, out string? winId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(winId);
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }
    }

    private static DateTimeOffset ConvertWallTimeToOffset(DateTime localTime, TimeZoneInfo tz)
    {
        DateTime unspecified = DateTime.SpecifyKind(localTime, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(unspecified))
        {
            DateTime probe = unspecified.AddHours(1);
            TimeSpan offsetAfterGap = tz.GetUtcOffset(probe);
            return new DateTimeOffset(probe, offsetAfterGap);
        }

        TimeSpan offset = tz.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset);
    }

    private static bool TryParseDuration(string raw, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        Match m = DurationRegex().Match(raw.Trim());
        if (!m.Success)
        {
            return false;
        }

        int sign = m.Groups[1].Value == "-" ? -1 : 1;
        int weeks = ParseGroupInt(m.Groups[2]);
        int days = ParseGroupInt(m.Groups[3]);
        int hours = ParseGroupInt(m.Groups[4]);
        int minutes = ParseGroupInt(m.Groups[5]);
        int seconds = ParseGroupInt(m.Groups[6]);

        duration = TimeSpan.FromTicks(sign * new TimeSpan(weeks * 7 + days, hours, minutes, seconds).Ticks);
        return true;
    }

    private static int ParseGroupInt(Group g) =>
        g.Success && int.TryParse(g.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static bool TryParseUtcOffset(string raw, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        string s = raw.Trim();
        if (s.Length is not (5 or 7))
        {
            return false;
        }

        int sign = s[0] switch
        {
            '+' => 1,
            '-' => -1,
            _ => 0
        };
        if (sign == 0)
        {
            return false;
        }

        if (!int.TryParse(s.AsSpan(1, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hh) ||
            !int.TryParse(s.AsSpan(3, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mm))
        {
            return false;
        }

        int ss = 0;
        if (s.Length == 7 && !int.TryParse(s.AsSpan(5, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out ss))
        {
            return false;
        }

        offset = TimeSpan.FromTicks(sign * new TimeSpan(hh, mm, ss).Ticks);
        return true;
    }

    private static List<string> UnfoldLines(string content)
    {
        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        string[] rawLines = normalized.Split('\n');
        var unfolded = new List<string>(rawLines.Length);

        foreach (string line in rawLines)
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && unfolded.Count > 0)
            {
                unfolded[^1] += line[1..];
            }
            else
            {
                unfolded.Add(line);
            }
        }

        return unfolded;
    }

    private static bool TrySplitContentLine(
        string line,
        out string name,
        out Dictionary<string, string> parameters,
        out string value)
    {
        name = string.Empty;
        parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        value = string.Empty;

        bool inQuotes = false;
        int colonIndex = -1;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ':' && !inQuotes)
            {
                colonIndex = i;
                break;
            }
        }

        if (colonIndex <= 0)
        {
            return false;
        }

        string header = line[..colonIndex];
        value = line[(colonIndex + 1)..];

        List<string> headerParts = SplitUnquoted(header, ';');
        if (headerParts.Count == 0)
        {
            return false;
        }

        name = headerParts[0].Trim();
        for (int i = 1; i < headerParts.Count; i++)
        {
            int eq = headerParts[i].IndexOf('=');
            if (eq > 0 && eq < headerParts[i].Length - 1)
            {
                string pKey = headerParts[i][..eq].Trim();
                string pVal = StripQuotes(headerParts[i][(eq + 1)..].Trim());
                parameters[pKey] = pVal;
            }
        }

        return !string.IsNullOrEmpty(name);
    }

    private static List<string> SplitUnquoted(string input, char separator)
    {
        var result = new List<string>();
        bool inQuotes = false;
        int start = 0;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == separator && !inQuotes)
            {
                result.Add(input[start..i]);
                start = i + 1;
            }
        }

        result.Add(input[start..]);
        return result;
    }

    private static string StripQuotes(string s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            return s[1..^1];
        }
        return s;
    }

    public static string UnescapeText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                char next = text[i + 1];
                switch (next)
                {
                    case '\\':
                        sb.Append('\\');
                        i++;
                        continue;
                    case ',':
                        sb.Append(',');
                        i++;
                        continue;
                    case ';':
                        sb.Append(';');
                        i++;
                        continue;
                    case 'n':
                    case 'N':
                        sb.Append('\n');
                        i++;
                        continue;
                }
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DurationRegex();
}

public sealed class IcsCalendarService : IDisposable
{
    public sealed class CachedCalendarEntry
    {
        public string CalendarId { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string RawIcs { get; set; } = string.Empty;
        public DateTimeOffset? LastSuccessUtc { get; set; }
        public string? LastError { get; set; }
    }

    private sealed class CalendarCacheMeta
    {
        public string CalendarId { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public DateTimeOffset? LastSuccessUtc { get; set; }
        public string? LastError { get; set; }
    }

    public sealed record TestCalendarResult(bool Success, int TodayEventCount, string Message);

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _cacheFilePath;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, CalendarCacheMeta> _cacheMeta = new(StringComparer.Ordinal);
    private readonly System.Threading.Timer _periodicTimer;
    private Func<AppConfig>? _configProvider;
    private int _currentIntervalMinutes = 60;
    private bool _disposed;

    private string _lastSyncSummaryKey = "SyncWaiting";
    private object[] _lastSyncSummaryArgs = Array.Empty<object>();

    public DateTimeOffset? LastSyncUtc { get; private set; }
    public string LastSyncSummary => _lastSyncSummaryArgs.Length == 0
        ? LocalizationService.Get(_lastSyncSummaryKey)
        : LocalizationService.Format(_lastSyncSummaryKey, _lastSyncSummaryArgs);

    public event EventHandler? CalendarsUpdated;

    public IcsCalendarService(string? cacheFilePathOverride = null, HttpMessageHandler? httpHandler = null)
    {
        if (string.IsNullOrWhiteSpace(cacheFilePathOverride))
        {
            Directory.CreateDirectory(AppPaths.ConfigDirectory);
            _cacheFilePath = AppPaths.CacheFilePath;
        }
        else
        {
            string? dir = Path.GetDirectoryName(cacheFilePathOverride);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
            _cacheFilePath = cacheFilePathOverride;
        }

        _httpClient = httpHandler is null ? new HttpClient() : new HttpClient(httpHandler, disposeHandler: false);
        _httpClient.Timeout = TimeSpan.FromSeconds(15);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("TaskbarTimeline/1.0");

        LoadCacheFromDisk();
        _periodicTimer = new System.Threading.Timer(_ => _ = OnPeriodicSyncAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void StartPeriodicSync(Func<AppConfig> configProvider, int intervalMinutes)
    {
        _configProvider = configProvider;
        UpdateSyncInterval(intervalMinutes);
    }

    public void UpdateSyncInterval(int intervalMinutes)
    {
        _currentIntervalMinutes = Math.Clamp(intervalMinutes, 1, 1440);
        if (_disposed || _configProvider is null)
        {
            return;
        }

        TimeSpan period = TimeSpan.FromMinutes(_currentIntervalMinutes);
        _periodicTimer.Change(period, period);
    }

    private async Task OnPeriodicSyncAsync()
    {
        if (_disposed || _configProvider is null)
        {
            return;
        }

        await SyncNowAsync(_configProvider()).ConfigureAwait(false);
    }

    public async Task SyncNowAsync(AppConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (_disposed)
        {
            return;
        }

        await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CalendarSourceConfig> enabled = config.Calendars.Where(c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.Url)).ToList();
            if (enabled.Count == 0)
            {
                LastSyncUtc = DateTimeOffset.UtcNow;
                _lastSyncSummaryKey = "SyncNoActiveCalendars";
                _lastSyncSummaryArgs = Array.Empty<object>();
                CalendarsUpdated?.Invoke(this, EventArgs.Empty);
                return;
            }

            int okCount = 0;
            int failCount = 0;
            var fetched = new List<(CalendarSourceConfig Cal, string Url, string RawIcs, DateTimeOffset Utc)>();
            var errors = new List<(CalendarSourceConfig Cal, string Url, string Error)>();

            foreach (CalendarSourceConfig cal in enabled)
            {
                string url = CalendarSourceConfig.NormalizeUrl(cal.Url);
                try
                {
                    using HttpResponseMessage resp = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    string rawIcs = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    fetched.Add((cal, url, rawIcs, DateTimeOffset.UtcNow));
                    okCount++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failCount++;
                    errors.Add((cal, url, ex.Message));
                }
            }

            lock (_cacheLock)
            {
                Dictionary<string, CachedCalendarEntry> diskCache = ReadCacheDictionaryFromDisk();
                foreach ((CalendarSourceConfig cal, string url, string rawIcs, DateTimeOffset utc) in fetched)
                {
                    diskCache[cal.Id] = new CachedCalendarEntry
                    {
                        CalendarId = cal.Id,
                        Url = url,
                        RawIcs = rawIcs,
                        LastSuccessUtc = utc,
                        LastError = null
                    };
                    _cacheMeta[cal.Id] = new CalendarCacheMeta
                    {
                        CalendarId = cal.Id,
                        Url = url,
                        LastSuccessUtc = utc,
                        LastError = null
                    };
                }

                foreach ((CalendarSourceConfig cal, string url, string err) in errors)
                {
                    if (diskCache.TryGetValue(cal.Id, out CachedCalendarEntry? existing))
                    {
                        existing.LastError = err;
                    }
                    else
                    {
                        diskCache[cal.Id] = new CachedCalendarEntry
                        {
                            CalendarId = cal.Id,
                            Url = url,
                            RawIcs = string.Empty,
                            LastSuccessUtc = null,
                            LastError = err
                        };
                    }

                    if (_cacheMeta.TryGetValue(cal.Id, out CalendarCacheMeta? meta))
                    {
                        meta.LastError = err;
                    }
                    else
                    {
                        _cacheMeta[cal.Id] = new CalendarCacheMeta
                        {
                            CalendarId = cal.Id,
                            Url = url,
                            LastSuccessUtc = null,
                            LastError = err
                        };
                    }
                }

                WriteCacheDictionaryToDisk(diskCache);
            }

            LastSyncUtc = DateTimeOffset.UtcNow;
            if (failCount == 0)
            {
                _lastSyncSummaryKey = "SyncOkFmt";
                _lastSyncSummaryArgs = new object[] { okCount, enabled.Count };
            }
            else
            {
                _lastSyncSummaryKey = "SyncPartialFmt";
                _lastSyncSummaryArgs = new object[] { okCount, failCount };
            }

            CalendarsUpdated?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<TestCalendarResult> SyncSingleCalendarAsync(
        CalendarSourceConfig cal,
        TimeZoneInfo targetTz,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cal);
        if (_disposed)
        {
            return new TestCalendarResult(false, 0, string.Empty);
        }

        string url = CalendarSourceConfig.NormalizeUrl(cal.Url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new TestCalendarResult(false, 0, LocalizationService.Get("TestInvalidUrl"));
        }

        await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using HttpResponseMessage resp = await _httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            string rawIcs = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!rawIcs.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            {
                string errMsg = LocalizationService.Get("TestNoVCalendar");
                RecordCalendarError(cal.Id, url, errMsg);
                return new TestCalendarResult(false, 0, errMsg);
            }

            DateTimeOffset syncedUtc = DateTimeOffset.UtcNow;
            lock (_cacheLock)
            {
                Dictionary<string, CachedCalendarEntry> diskCache = ReadCacheDictionaryFromDisk();
                diskCache[cal.Id] = new CachedCalendarEntry
                {
                    CalendarId = cal.Id,
                    Url = url,
                    RawIcs = rawIcs,
                    LastSuccessUtc = syncedUtc,
                    LastError = null
                };
                WriteCacheDictionaryToDisk(diskCache);

                _cacheMeta[cal.Id] = new CalendarCacheMeta
                {
                    CalendarId = cal.Id,
                    Url = url,
                    LastSuccessUtc = syncedUtc,
                    LastError = null
                };
            }

            LastSyncUtc = syncedUtc;
            _lastSyncSummaryKey = "SyncOkFmt";
            _lastSyncSummaryArgs = new object[] { 1, 1 };

            DateTime todayInTz = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, targetTz).Date;
            List<TimelineEvent> todayEvents = IcsParser.ParseEventsForDate(rawIcs, cal.Id, cal.CustomUpcomingColorHex, todayInTz, targetTz);
            CalendarsUpdated?.Invoke(this, EventArgs.Empty);
            return new TestCalendarResult(true, todayEvents.Count, LocalizationService.Format("TestSuccessFmt", todayEvents.Count));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordCalendarError(cal.Id, url, ex.Message);
            return new TestCalendarResult(false, 0, LocalizationService.Format("TestErrorFmt", ex.Message));
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private void RecordCalendarError(string calendarId, string url, string errorMessage)
    {
        lock (_cacheLock)
        {
            if (_cacheMeta.TryGetValue(calendarId, out CalendarCacheMeta? meta))
            {
                meta.LastError = errorMessage;
            }
            else
            {
                _cacheMeta[calendarId] = new CalendarCacheMeta
                {
                    CalendarId = calendarId,
                    Url = url,
                    LastSuccessUtc = null,
                    LastError = errorMessage
                };
            }
        }
    }

    public async Task<TestCalendarResult> TestCalendarUrlAsync(string? rawUrl, TimeZoneInfo targetTz, CancellationToken cancellationToken = default)
    {
        string url = CalendarSourceConfig.NormalizeUrl(rawUrl);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new TestCalendarResult(false, 0, LocalizationService.Get("TestInvalidUrl"));
        }

        try
        {
            using HttpResponseMessage resp = await _httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            string ics = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!ics.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            {
                return new TestCalendarResult(false, 0, LocalizationService.Get("TestNoVCalendar"));
            }

            DateTime todayInTz = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, targetTz).Date;
            List<TimelineEvent> todayEvents = IcsParser.ParseEventsForDate(ics, "test", null, todayInTz, targetTz);
            return new TestCalendarResult(true, todayEvents.Count, LocalizationService.Format("TestSuccessFmt", todayEvents.Count));
        }
        catch (Exception ex)
        {
            return new TestCalendarResult(false, 0, LocalizationService.Format("TestErrorFmt", ex.Message));
        }
    }

    public void SetCachedCalendarPayload(string calendarId, string url, string rawIcs)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string normalizedUrl = CalendarSourceConfig.NormalizeUrl(url);
        lock (_cacheLock)
        {
            Dictionary<string, CachedCalendarEntry> diskCache = ReadCacheDictionaryFromDisk();
            diskCache[calendarId] = new CachedCalendarEntry
            {
                CalendarId = calendarId,
                Url = normalizedUrl,
                RawIcs = rawIcs,
                LastSuccessUtc = now,
                LastError = null
            };
            WriteCacheDictionaryToDisk(diskCache);

            _cacheMeta[calendarId] = new CalendarCacheMeta
            {
                CalendarId = calendarId,
                Url = normalizedUrl,
                LastSuccessUtc = now,
                LastError = null
            };
        }
    }

    public string? GetCalendarStatusError(string calendarId)
    {
        lock (_cacheLock)
        {
            return _cacheMeta.TryGetValue(calendarId, out CalendarCacheMeta? entry) ? entry.LastError : null;
        }
    }

    public List<TimelineEvent> GetEventsForDate(DateTime dateInTargetTz, AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        TimeZoneInfo tz = config.ResolveTimeZone();
        var allEvents = new List<TimelineEvent>();

        List<(CalendarSourceConfig Cal, string RawIcs)> snapshot = new();
        lock (_cacheLock)
        {
            Dictionary<string, CachedCalendarEntry> diskCache = ReadCacheDictionaryFromDisk();
            foreach (CalendarSourceConfig cal in config.Calendars)
            {
                if (!cal.IsEnabled)
                {
                    continue;
                }

                if (diskCache.TryGetValue(cal.Id, out CachedCalendarEntry? entry) && !string.IsNullOrWhiteSpace(entry.RawIcs))
                {
                    snapshot.Add((cal, entry.RawIcs));
                }
            }
        }

        foreach ((CalendarSourceConfig cal, string rawIcs) in snapshot)
        {
            List<TimelineEvent> parsed = IcsParser.ParseEventsForDate(
                rawIcs,
                cal.Id,
                cal.CustomUpcomingColorHex,
                dateInTargetTz.Date,
                tz,
                cal.Name);
            allEvents.AddRange(parsed);
        }

        allEvents.Sort((a, b) =>
        {
            int cmp = a.Start.CompareTo(b.Start);
            if (cmp != 0) return cmp;
            cmp = a.End.CompareTo(b.End);
            if (cmp != 0) return cmp;
            return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        });

        return allEvents;
    }

    private void LoadCacheFromDisk()
    {
        try
        {
            Dictionary<string, CachedCalendarEntry> entries = ReadCacheDictionaryFromDisk();
            if (entries.Count == 0)
            {
                return;
            }

            DateTimeOffset? latestSuccess = null;
            lock (_cacheLock)
            {
                _cacheMeta.Clear();
                foreach ((string key, CachedCalendarEntry val) in entries)
                {
                    if (val is not null)
                    {
                        _cacheMeta[key] = new CalendarCacheMeta
                        {
                            CalendarId = val.CalendarId,
                            Url = val.Url,
                            LastSuccessUtc = val.LastSuccessUtc,
                            LastError = val.LastError
                        };
                        if (val.LastSuccessUtc.HasValue && (!latestSuccess.HasValue || val.LastSuccessUtc.Value > latestSuccess.Value))
                        {
                            latestSuccess = val.LastSuccessUtc.Value;
                        }
                    }
                }
            }

            if (latestSuccess.HasValue)
            {
                LastSyncUtc = latestSuccess;
                _lastSyncSummaryKey = "SyncCacheLoaded";
                _lastSyncSummaryArgs = Array.Empty<object>();
            }
        }
        catch
        {
        }
    }

    private Dictionary<string, CachedCalendarEntry> ReadCacheDictionaryFromDisk()
    {
        try
        {
            if (!File.Exists(_cacheFilePath))
            {
                return new Dictionary<string, CachedCalendarEntry>(StringComparer.Ordinal);
            }

            using FileStream fs = File.OpenRead(_cacheFilePath);
            var entries = JsonSerializer.Deserialize<Dictionary<string, CachedCalendarEntry>>(fs, CacheJsonOptions);
            return entries is not null
                ? new Dictionary<string, CachedCalendarEntry>(entries, StringComparer.Ordinal)
                : new Dictionary<string, CachedCalendarEntry>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, CachedCalendarEntry>(StringComparer.Ordinal);
        }
    }

    private void WriteCacheDictionaryToDisk(Dictionary<string, CachedCalendarEntry> snapshot)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_cacheFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = _cacheFilePath + ".tmp";
            using (FileStream fs = File.Create(tmp))
            {
                JsonSerializer.Serialize(fs, snapshot, CacheJsonOptions);
            }
            File.Move(tmp, _cacheFilePath, overwrite: true);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _periodicTimer.Dispose();
        _httpClient.Dispose();
        _syncLock.Dispose();
    }
}
