using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TaskbarTimeline.Models;
using TaskbarTimeline.Services;
using TaskbarTimeline.UI;

namespace TaskbarTimeline.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Console.WriteLine("=== TaskbarTimeline Automated Test Suite ===");

        RunTest("URL normalization (webcal/webcals)", TestUrlNormalization);
        RunTest("ICS: UTC, TZID (IANA & quoted), floating dates", TestIcsDatesAndTimeZones);
        RunTest("ICS: Folded lines & escaped text", TestIcsFoldingAndEscaping);
        RunTest("ICS: Nested VALARM properties ignored", TestIcsValarmIgnored);
        RunTest("ICS: All-day (VALUE=DATE), >=24h, STATUS:CANCELLED excluded", TestIcsExclusions);
        RunTest("ICS: DURATION support", TestIcsDuration);
        RunTest("ICS: RRULE DAILY with INTERVAL, COUNT, UNTIL", TestRRuleDaily);
        RunTest("ICS: RRULE WEEKLY with BYDAY", TestRRuleWeeklyByDay);
        RunTest("ICS: RRULE MONTHLY BYDAY ordinals (2MO, -1FR) & BYMONTHDAY=-1", TestRRuleMonthly);
        RunTest("ICS: RRULE YEARLY", TestRRuleYearly);
        RunTest("ICS: EXDATE exclusions", TestIcsExDate);
        RunTest("ICS: RECURRENCE-ID rescheduled and cancelled", TestIcsRecurrenceId);
        RunTest("ICS: Midnight-crossing events & day fractions", TestMidnightCrossing);
        RunTest("ICS: DST wall-clock preservation across spring forward", TestDstWallClockPreservation);
        RunTest("TimelineEvent.ComputeState boundary conditions", TestComputeStateBoundaries);
        RunTest("HoverLayoutEngine 1-row vs 2-row overlap layout", TestHoverLayoutEngine);
        RunTest("HoverLayoutEngine vertical interval subtraction (marker card gaps)", TestVerticalIntervalSubtraction);
        RunTest("ConfigService defaults, round-trip, normalize, corrupt backup, hot-reload", TestConfigService);
        RunTest("IcsCalendarService offline cache persistence and calendar toggle", TestIcsCalendarServiceOfflineCache);
        RunTest("SettingsWindow STA instantiation (slider coercion safety)", TestSettingsWindowInstantiation);
        RunTest("Localization EN default, RU switching, and key parity", TestLocalizationDefaultsAndSwitching);
        RunTest("AppPaths portable config/ and logs/ directory layout", TestAppPathsLayout);
        RunTest("Yandex-style ICS (VTIMEZONE + RRULE + EXDATE + RECURRENCE-ID) and SyncSingleCalendarAsync", TestYandexStyleRecurringAndSingleSync);
        RunTest("MaximizedWindowMonitorService work-area & snap coverage helpers", TestMaximizedWindowCoverageHelpers);

        Console.WriteLine();
        Console.WriteLine($"Summary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertEqual<T>(T actual, T expected, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new InvalidOperationException($"{label}: expected '{expected}', got '{actual}'.");
        }
    }

    private static void TestUrlNormalization()
    {
        AssertEqual(CalendarSourceConfig.NormalizeUrl("  webcal://example.com/cal.ics "), "https://example.com/cal.ics", "webcal://");
        AssertEqual(CalendarSourceConfig.NormalizeUrl("WEBCALS://example.com/cal.ics"), "https://example.com/cal.ics", "WEBCALS://");
        AssertEqual(CalendarSourceConfig.NormalizeUrl("https://example.com/a.ics"), "https://example.com/a.ics", "https://");
        AssertEqual(CalendarSourceConfig.NormalizeUrl(null), string.Empty, "null url");
    }

    private static void TestIcsDatesAndTimeZones()
    {
        TimeZoneInfo utc = TimeZoneInfo.Utc;
        string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:utc-1
            SUMMARY:UTC Meeting
            DTSTART:20260510T100000Z
            DTEND:20260510T110000Z
            END:VEVENT
            BEGIN:VEVENT
            UID:tzid-1
            SUMMARY:NY Meeting
            DTSTART;TZID="America/New_York":20260510T090000
            DTEND;TZID="America/New_York":20260510T100000
            END:VEVENT
            BEGIN:VEVENT
            UID:float-1
            SUMMARY:Floating Meeting
            DTSTART:20260510T150000
            DTEND:20260510T160000
            END:VEVENT
            END:VCALENDAR
            """;

        List<TimelineEvent> events = IcsParser.ParseEventsForDate(ics, "cal1", null, new DateTime(2026, 5, 10), utc);
        AssertEqual(events.Count, 3, "event count");
        AssertEqual(events[0].Title, "UTC Meeting", "UTC title");
        AssertEqual(events[0].Start.UtcDateTime, new DateTime(2026, 5, 10, 10, 0, 0, DateTimeKind.Utc), "UTC start");

        // May 10 in New York is EDT (UTC-4), so 09:00 EDT == 13:00 UTC
        AssertEqual(events[1].Title, "NY Meeting", "NY title");
        AssertEqual(events[1].Start.UtcDateTime, new DateTime(2026, 5, 10, 13, 0, 0, DateTimeKind.Utc), "NY start in UTC");

        // Floating uses target TZ (UTC)
        AssertEqual(events[2].Title, "Floating Meeting", "Floating title");
        AssertEqual(events[2].Start.UtcDateTime, new DateTime(2026, 5, 10, 15, 0, 0, DateTimeKind.Utc), "Floating start");
    }

    private static void TestIcsFoldingAndEscaping()
    {
        string ics = "BEGIN:VCALENDAR\r\n" +
                     "BEGIN:VEVENT\r\n" +
                     "UID:fold-1\r\n" +
                     "SUMMARY:Project\\, Phase 1\\; Part\r\n" +
                     "  A\\\\B\\nLine2\\NLine3\r\n" +
                     "DTSTART:20260510T080000Z\r\n" +
                     "DTEND:20260510T090000Z\r\n" +
                     "END:VEVENT\r\n" +
                     "END:VCALENDAR\r\n";

        List<TimelineEvent> events = IcsParser.ParseEventsForDate(ics, "c1", null, new DateTime(2026, 5, 10), TimeZoneInfo.Utc);
        AssertEqual(events.Count, 1, "folded event count");
        AssertEqual(events[0].Title, "Project, Phase 1; Part A\\B\nLine2\nLine3", "unescaped folded summary");
    }

    private static void TestIcsValarmIgnored()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:alarm-1
            SUMMARY:Real Event Title
            DTSTART:20260510T120000Z
            DTEND:20260510T130000Z
            BEGIN:VALARM
            ACTION:DISPLAY
            TRIGGER:-PT15M
            DURATION:PT5M
            SUMMARY:Alarm Reminder Should Not Overwrite
            END:VALARM
            END:VEVENT
            END:VCALENDAR
            """;

        List<TimelineEvent> events = IcsParser.ParseEventsForDate(ics, "c1", null, new DateTime(2026, 5, 10), TimeZoneInfo.Utc);
        AssertEqual(events.Count, 1, "event count");
        AssertEqual(events[0].Title, "Real Event Title", "title not overwritten by VALARM");
        AssertEqual(events[0].End - events[0].Start, TimeSpan.FromHours(1), "duration not overwritten by VALARM");
    }

    private static void TestIcsExclusions()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:allday-1
            SUMMARY:All Day
            DTSTART;VALUE=DATE:20260510
            DTEND;VALUE=DATE:20260511
            END:VEVENT
            BEGIN:VEVENT
            UID:long-24h
            SUMMARY:24h Event
            DTSTART:20260510T000000Z
            DTEND:20260511T000000Z
            END:VEVENT
            BEGIN:VEVENT
            UID:cancelled-1
            SUMMARY:Cancelled
            STATUS:CANCELLED
            DTSTART:20260510T100000Z
            DTEND:20260510T110000Z
            END:VEVENT
            BEGIN:VEVENT
            UID:valid-1
            SUMMARY:Valid
            DTSTART:20260510T140000Z
            DTEND:20260510T150000Z
            END:VEVENT
            END:VCALENDAR
            """;

        List<TimelineEvent> events = IcsParser.ParseEventsForDate(ics, "c1", null, new DateTime(2026, 5, 10), TimeZoneInfo.Utc);
        AssertEqual(events.Count, 1, "only valid non-all-day active event");
        AssertEqual(events[0].Uid, "valid-1", "valid uid");
    }

    private static void TestIcsDuration()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:dur-1
            SUMMARY:Standup
            DTSTART:20260510T093000Z
            DURATION:PT1H15M
            END:VEVENT
            END:VCALENDAR
            """;

        List<TimelineEvent> events = IcsParser.ParseEventsForDate(ics, "c1", null, new DateTime(2026, 5, 10), TimeZoneInfo.Utc);
        AssertEqual(events.Count, 1, "duration event count");
        AssertEqual(events[0].End - events[0].Start, TimeSpan.FromMinutes(75), "duration parsed");
    }

    private static void TestRRuleDaily()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:daily-1
            SUMMARY:Daily Sync
            DTSTART:20260501T090000Z
            DURATION:PT30M
            RRULE:FREQ=DAILY;INTERVAL=2;COUNT=4
            END:VEVENT
            BEGIN:VEVENT
            UID:daily-until
            SUMMARY:Daily Until
            DTSTART:20260501T110000Z
            DURATION:PT30M
            RRULE:FREQ=DAILY;UNTIL=20260503T110000Z
            END:VEVENT
            END:VCALENDAR
            """;

        // May 1, 3, 5, 7 for daily-1; May 1, 2, 3 for daily-until
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 3), TimeZoneInfo.Utc).Count, 2, "May 3 count");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 4), TimeZoneInfo.Utc).Count, 0, "May 4 count");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 7), TimeZoneInfo.Utc).Count, 1, "May 7 count");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 9), TimeZoneInfo.Utc).Count, 0, "May 9 past COUNT");
    }

    private static void TestRRuleWeeklyByDay()
    {
        // 2026-05-04 is Monday
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:weekly-1
            SUMMARY:MWF
            DTSTART:20260504T100000Z
            DURATION:PT1H
            RRULE:FREQ=WEEKLY;BYDAY=MO,WE,FR;COUNT=4
            END:VEVENT
            END:VCALENDAR
            """;

        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 4), TimeZoneInfo.Utc).Count, 1, "Mon May 4");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 5), TimeZoneInfo.Utc).Count, 0, "Tue May 5");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 6), TimeZoneInfo.Utc).Count, 1, "Wed May 6");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 8), TimeZoneInfo.Utc).Count, 1, "Fri May 8");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 11), TimeZoneInfo.Utc).Count, 1, "Mon May 11 (#4)");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 13), TimeZoneInfo.Utc).Count, 0, "Wed May 13 (past COUNT)");
    }

    private static void TestRRuleMonthly()
    {
        // May 2026: 2nd Monday is May 11; last Friday is May 29; last day of month (-1) is May 31
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:m-2mo
            SUMMARY:2nd Monday
            DTSTART:20260112T100000Z
            DURATION:PT1H
            RRULE:FREQ=MONTHLY;BYDAY=2MO
            END:VEVENT
            BEGIN:VEVENT
            UID:m-lastfr
            SUMMARY:Last Friday
            DTSTART:20260130T140000Z
            DURATION:PT1H
            RRULE:FREQ=MONTHLY;BYDAY=-1FR
            END:VEVENT
            BEGIN:VEVENT
            UID:m-lastday
            SUMMARY:Month End
            DTSTART:20260131T170000Z
            DURATION:PT30M
            RRULE:FREQ=MONTHLY;BYMONTHDAY=-1
            END:VEVENT
            END:VCALENDAR
            """;

        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 11), TimeZoneInfo.Utc)[0].Uid, "m-2mo", "2nd Monday May 11");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 29), TimeZoneInfo.Utc)[0].Uid, "m-lastfr", "Last Friday May 29");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 31), TimeZoneInfo.Utc)[0].Uid, "m-lastday", "Month End May 31");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 2, 28), TimeZoneInfo.Utc)[0].Uid, "m-lastday", "Month End Feb 28");
    }

    private static void TestRRuleYearly()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:yearly-1
            SUMMARY:Annual Review
            DTSTART:20240515T100000Z
            DURATION:PT1H
            RRULE:FREQ=YEARLY
            END:VEVENT
            END:VCALENDAR
            """;

        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 15), TimeZoneInfo.Utc).Count, 1, "Yearly 2026-05-15");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 16), TimeZoneInfo.Utc).Count, 0, "Yearly non-match");
    }

    private static void TestIcsExDate()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:ex-1
            SUMMARY:Standup
            DTSTART:20260501T090000Z
            DURATION:PT30M
            RRULE:FREQ=DAILY;COUNT=4
            EXDATE:20260502T090000Z,20260503T090000Z
            END:VEVENT
            END:VCALENDAR
            """;

        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 1), TimeZoneInfo.Utc).Count, 1, "May 1 included");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 2), TimeZoneInfo.Utc).Count, 0, "May 2 excluded");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 3), TimeZoneInfo.Utc).Count, 0, "May 3 excluded");
        AssertEqual(IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 4), TimeZoneInfo.Utc).Count, 1, "May 4 included");
    }

    private static void TestIcsRecurrenceId()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:rec-1
            SUMMARY:Weekly Sync
            DTSTART:20260501T100000Z
            DURATION:PT1H
            RRULE:FREQ=DAILY;COUNT=4
            END:VEVENT
            BEGIN:VEVENT
            UID:rec-1
            RECURRENCE-ID:20260502T100000Z
            SUMMARY:Weekly Sync (Moved)
            DTSTART:20260502T150000Z
            DURATION:PT1H
            END:VEVENT
            BEGIN:VEVENT
            UID:rec-1
            RECURRENCE-ID:20260503T100000Z
            STATUS:CANCELLED
            DTSTART:20260503T100000Z
            END:VEVENT
            END:VCALENDAR
            """;

        List<TimelineEvent> may2 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 2), TimeZoneInfo.Utc);
        AssertEqual(may2.Count, 1, "May 2 overridden count");
        AssertEqual(may2[0].Title, "Weekly Sync (Moved)", "May 2 overridden title");
        AssertEqual(may2[0].Start.UtcDateTime.Hour, 15, "May 2 overridden hour");

        List<TimelineEvent> may3 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 3), TimeZoneInfo.Utc);
        AssertEqual(may3.Count, 0, "May 3 cancelled override");

        List<TimelineEvent> may4 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 4), TimeZoneInfo.Utc);
        AssertEqual(may4.Count, 1, "May 4 normal occurrence");
        AssertEqual(may4[0].Start.UtcDateTime.Hour, 10, "May 4 normal hour");
    }

    private static void TestMidnightCrossing()
    {
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:night-1
            SUMMARY:Deployment Window
            DTSTART:20260510T230000Z
            DTEND:20260511T010000Z
            END:VEVENT
            END:VCALENDAR
            """;

        List<TimelineEvent> day1 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 10), TimeZoneInfo.Utc);
        AssertEqual(day1.Count, 1, "appears on start day");
        (double s1, double e1) = day1[0].GetDayFractionRange(new DateTime(2026, 5, 10), TimeZoneInfo.Utc);
        Assert(Math.Abs(s1 - (23.0 / 24.0)) < 1e-6 && Math.Abs(e1 - 1.0) < 1e-6, "day1 fraction [23/24, 1.0]");

        List<TimelineEvent> day2 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 5, 11), TimeZoneInfo.Utc);
        AssertEqual(day2.Count, 1, "appears on next day");
        (double s2, double e2) = day2[0].GetDayFractionRange(new DateTime(2026, 5, 11), TimeZoneInfo.Utc);
        Assert(Math.Abs(s2 - 0.0) < 1e-6 && Math.Abs(e2 - (1.0 / 24.0)) < 1e-6, "day2 fraction [0.0, 1/24]");
    }

    private static void TestDstWallClockPreservation()
    {
        // US Eastern DST spring forward occurs on Sunday 2026-03-08 (EST -05:00 -> EDT -04:00)
        string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:dst-1
            SUMMARY:NY 9AM Daily
            DTSTART;TZID=America/New_York:20260307T090000
            DURATION:PT1H
            RRULE:FREQ=DAILY;COUNT=3
            END:VEVENT
            END:VCALENDAR
            """;

        TimeZoneInfo nyTz = AppConfig.ResolveTimeZone("America/New_York");

        List<TimelineEvent> mar7 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 3, 7), TimeZoneInfo.Utc);
        AssertEqual(mar7.Count, 1, "Mar 7 event");
        AssertEqual(mar7[0].Start.UtcDateTime.Hour, 14, "Mar 7 09:00 EST == 14:00 UTC");

        List<TimelineEvent> mar8 = IcsParser.ParseEventsForDate(ics, "c", null, new DateTime(2026, 3, 8), TimeZoneInfo.Utc);
        AssertEqual(mar8.Count, 1, "Mar 8 event");
        AssertEqual(mar8[0].Start.UtcDateTime.Hour, 13, "Mar 8 09:00 EDT == 13:00 UTC");
        AssertEqual(TimeZoneInfo.ConvertTime(mar8[0].Start, nyTz).Hour, 9, "Mar 8 wall-clock hour in NY is still 9");
    }

    private static void TestComputeStateBoundaries()
    {
        var start = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
        var end = start.AddMinutes(30);
        var ev = new TimelineEvent { Start = start, End = end };

        AssertEqual(ev.ComputeState(start.AddSeconds(-11), 10), EventState.Upcoming, "-11s -> Upcoming");
        AssertEqual(ev.ComputeState(start.AddSeconds(-10), 10), EventState.Active, "-10s -> Active");
        AssertEqual(ev.ComputeState(end.AddSeconds(-1), 10), EventState.Active, "End-1s -> Active");
        AssertEqual(ev.ComputeState(end, 10), EventState.Past, "End -> Past");
    }

    private static void TestHoverLayoutEngine()
    {
        var ev1 = new TimelineEvent { Title = "A" };
        var ev2 = new TimelineEvent { Title = "B" };
        var ev3 = new TimelineEvent { Title = "C" };

        // Case 1: non-overlapping => 1 row, HasOverlap=false
        var nonOverlap = HoverLayoutEngine.ComputeLayout(
            new[]
            {
                new HoverLayoutEngine.LayoutInput(ev1, 0.10, 0.20),
                new HoverLayoutEngine.LayoutInput(ev2, 0.50, 0.60)
            },
            canvasWidth: 1000,
            minEventWidthPx: 3);

        AssertEqual(nonOverlap.Count, 2, "non-overlap count");
        Assert(nonOverlap.All(x => x.Row == 0 && x.RowCount == 1 && !x.HasOverlap), "non-overlapping items must get Row=0, RowCount=1, HasOverlap=false");

        // Case 2: 2-way overlap => 2 rows, HasOverlap=true
        var overlap = HoverLayoutEngine.ComputeLayout(
            new[]
            {
                new HoverLayoutEngine.LayoutInput(ev1, 0.20, 0.40),
                new HoverLayoutEngine.LayoutInput(ev2, 0.30, 0.50),
                new HoverLayoutEngine.LayoutInput(ev3, 0.45, 0.60)
            },
            canvasWidth: 1000,
            minEventWidthPx: 3);

        AssertEqual(overlap.Count, 3, "overlap cluster count");
        Assert(overlap.All(x => x.RowCount == 2 && x.HasOverlap), "overlapping cluster must split into RowCount=2 with HasOverlap=true");
        AssertEqual(overlap[0].Row, 0, "first in cluster Row=0");
        AssertEqual(overlap[1].Row, 1, "second overlapping Row=1");
        AssertEqual(overlap[2].Row, 0, "third fits back into Row=0");

        // Case 3: 3-way simultaneous overlap => 3 lanes
        var threeWay = HoverLayoutEngine.ComputeLayout(
            new[]
            {
                new HoverLayoutEngine.LayoutInput(ev1, 0.20, 0.50),
                new HoverLayoutEngine.LayoutInput(ev2, 0.25, 0.55),
                new HoverLayoutEngine.LayoutInput(ev3, 0.30, 0.60)
            },
            canvasWidth: 1000,
            minEventWidthPx: 3,
            stackOverlapsInHover: true);

        Assert(threeWay.All(x => x.RowCount == 3 && x.HasOverlap), "3-way simultaneous overlap must split into RowCount=3");

        // Case 4: stackOverlapsInHover=false keeps all in RowCount=1 while marking HasOverlap=true
        var unstacked = HoverLayoutEngine.ComputeLayout(
            new[]
            {
                new HoverLayoutEngine.LayoutInput(ev1, 0.20, 0.50),
                new HoverLayoutEngine.LayoutInput(ev2, 0.30, 0.60)
            },
            canvasWidth: 1000,
            minEventWidthPx: 3,
            stackOverlapsInHover: false);

        Assert(unstacked.All(x => x.Row == 0 && x.RowCount == 1 && x.HasOverlap), "unstacked overlap keeps RowCount=1 and HasOverlap=true");
    }

    private static void TestVerticalIntervalSubtraction()
    {
        // Unobstructed span
        var full = HoverLayoutEngine.SubtractVerticalIntervals(0, 56, Array.Empty<(double, double)>());
        AssertEqual(full.Count, 1, "no blocked intervals -> 1 full segment");
        AssertEqual(full[0].Top, 0.0, "full top");
        AssertEqual(full[0].Bottom, 56.0, "full bottom");

        // Single-row card in middle
        var oneCard = HoverLayoutEngine.SubtractVerticalIntervals(0, 56, new[] { (12.0, 42.0) });
        AssertEqual(oneCard.Count, 2, "1 middle card -> 2 segments");
        AssertEqual(oneCard[0], (0.0, 12.0), "top segment above card");
        AssertEqual(oneCard[1], (42.0, 56.0), "bottom segment below card");

        // Two-row overlapping cards + merging overlapping blocked intervals
        var twoCards = HoverLayoutEngine.SubtractVerticalIntervals(0, 56, new[] { (8.0, 26.0), (24.0, 46.0) });
        AssertEqual(twoCards.Count, 2, "merged overlapping cards -> 2 outer segments");
        AssertEqual(twoCards[0], (0.0, 8.0), "outer top");
        AssertEqual(twoCards[1], (46.0, 56.0), "outer bottom");
    }

    private static void TestConfigService()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TaskbarTimelineTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var svc = new ConfigService(tempDir, enableFileWatcher: false))
            {
                AppConfig defaults = svc.Load();
                Assert(File.Exists(svc.ConfigFilePath), "config.json created on first Load");
                AssertEqual(defaults.SyncIntervalMinutes, 60, "default SyncIntervalMinutes");
                AssertEqual(defaults.IdleTrackHeight, 2, "default IdleTrackHeight");
                AssertEqual(defaults.HoverHeight, 48, "default HoverHeight");
                AssertEqual(defaults.HoverDelayMs, 200, "default HoverDelayMs");
                AssertEqual(defaults.HoverBackgroundOpacity, 0.88, "default HoverBackgroundOpacity");
                AssertEqual(defaults.TickAlignment, TickAlignment.Center, "default TickAlignment");
                AssertEqual(defaults.TickBaseHeight, 8, "default TickBaseHeight");
                AssertEqual(defaults.HourLabelStep, 1, "default HourLabelStep");
                AssertEqual(defaults.ShowHourLabels, false, "default ShowHourLabels");
                AssertEqual(defaults.ShowTrackInHover, false, "default ShowTrackInHover");
                AssertEqual(defaults.AvoidCuttingCardText, true, "default AvoidCuttingCardText");
                AssertEqual(defaults.EnableInspectorTooltip, true, "default EnableInspectorTooltip");
                AssertEqual(defaults.TimeZoneId, "Local", "default TimeZoneId");
                AssertEqual(defaults.AutostartEnabled, true, "default AutostartEnabled");
                AssertEqual(defaults.DisplayMode, MonitorDisplayMode.PrimaryOnly, "default DisplayMode");
                AssertEqual(defaults.AlwaysOpaqueIdleTrack, false, "default AlwaysOpaqueIdleTrack");
                AssertEqual(defaults.Language, LocalizationService.AutoLanguage, "default Language");

                string rawJson = File.ReadAllText(svc.ConfigFilePath);
                Assert(rawJson.Contains("\"primary\"", StringComparison.Ordinal), "DisplayMode serialized as 'primary'");
                Assert(rawJson.Contains("\"center\"", StringComparison.Ordinal), "TickAlignment serialized as 'center'");
                Assert(rawJson.Contains("\"active-upcoming-past\"", StringComparison.Ordinal), "IdleOverlapPriority serialized as 'active-upcoming-past'");

                // Normalization / clamping + round-trip
                defaults.IdleTrackHeight = 999;
                defaults.HoverHeight = 5;
                defaults.TickBaseHeight = 99;
                defaults.HourLabelStep = 7;
                defaults.TaskbarColor = "not-a-color";
                defaults.DisplayMode = MonitorDisplayMode.AllMonitors;
                defaults.AlwaysOpaqueIdleTrack = true;
                defaults.TickAlignment = TickAlignment.Bottom;
                defaults.IdleOverlapPriority = IdleOverlapPriority.PastUpcomingActive;
                defaults.Calendars.Add(new CalendarSourceConfig
                {
                    Name = "Test",
                    Url = "webcal://example.com/test.ics",
                    CustomUpcomingColorHex = "badhex"
                });

                svc.Save(defaults);
                string savedJson = File.ReadAllText(svc.ConfigFilePath);
                Assert(savedJson.Contains("\"all\"", StringComparison.Ordinal), "AllMonitors serialized as 'all'");
                AppConfig loaded = svc.Load();
                AssertEqual(loaded.IdleTrackHeight, 12, "IdleTrackHeight clamped to 12");
                AssertEqual(loaded.HoverHeight, 32, "HoverHeight clamped to 32");
                AssertEqual(loaded.TickBaseHeight, 24, "TickBaseHeight clamped to 24");
                AssertEqual(loaded.HourLabelStep, 1, "Invalid HourLabelStep normalized to 1");
                AssertEqual(loaded.TaskbarColor, "#1C1F26", "invalid hex reset to default");
                AssertEqual(loaded.DisplayMode, MonitorDisplayMode.AllMonitors, "DisplayMode round-trip");
                AssertEqual(loaded.AlwaysOpaqueIdleTrack, true, "AlwaysOpaqueIdleTrack round-trip");
                AssertEqual(loaded.TickAlignment, TickAlignment.Bottom, "TickAlignment round-trip");
                AssertEqual(loaded.IdleOverlapPriority, IdleOverlapPriority.PastUpcomingActive, "IdleOverlapPriority round-trip");
                AssertEqual(loaded.Calendars[0].Url, "https://example.com/test.ics", "webcal normalized on save/load");
                Assert(loaded.Calendars[0].CustomUpcomingColorHex is null, "invalid custom color cleared");

                // Corrupt JSON recovery
                File.WriteAllText(svc.ConfigFilePath, "{ broken json !!!");
                AppConfig recovered = svc.Load();
                Assert(File.Exists(svc.ConfigFilePath + ".bak"), "corrupt config backed up to .bak");
                AssertEqual(recovered.IdleTrackHeight, 2, "recovered default IdleTrackHeight");
            }

            // FileSystemWatcher hot-reload test
            using (var watcherSvc = new ConfigService(tempDir, enableFileWatcher: true))
            {
                watcherSvc.Load();
                using var reloadedSignal = new ManualResetEventSlim(false);
                AppConfig? hotConfig = null;
                watcherSvc.ConfigChanged += (_, cfg) =>
                {
                    hotConfig = cfg;
                    reloadedSignal.Set();
                };

                // Wait briefly past internal suppress window then modify externally
                Thread.Sleep(750);
                string updatedJson = File.ReadAllText(watcherSvc.ConfigFilePath)
                    .Replace("\"IdleTrackHeight\": 2", "\"IdleTrackHeight\": 7", StringComparison.Ordinal);
                File.WriteAllText(watcherSvc.ConfigFilePath, updatedJson);

                bool signaled = reloadedSignal.Wait(TimeSpan.FromSeconds(5));
                Assert(signaled && hotConfig is not null, "ConfigChanged fired on external file edit");
                AssertEqual(hotConfig!.IdleTrackHeight, 7, "hot-reloaded IdleTrackHeight");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                }
            }
        }
    }

    private static void TestIcsCalendarServiceOfflineCache()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TaskbarTimelineCacheTests_" + Guid.NewGuid().ToString("N"));
        string cachePath = Path.Combine(tempDir, "cache.json");
        try
        {
            string calId = "work-cal";
            string ics = """
                BEGIN:VCALENDAR
                BEGIN:VEVENT
                UID:cached-1
                SUMMARY:Offline Synced Meeting
                DTSTART:20260510T100000Z
                DTEND:20260510T110000Z
                END:VEVENT
                END:VCALENDAR
                """;

            using (var svc1 = new IcsCalendarService(cachePath))
            {
                svc1.SetCachedCalendarPayload(calId, "webcal://example.com/work.ics", ics);
            }

            Assert(File.Exists(cachePath), "cache.json persisted to disk");

            using var svc2 = new IcsCalendarService(cachePath);
            Assert(svc2.LastSyncUtc.HasValue, "LastSyncUtc restored from cache.json");

            AppConfig cfg = AppConfig.CreateDefault();
            cfg.TimeZoneId = TimeZoneInfo.Utc.Id;
            cfg.Calendars.Add(new CalendarSourceConfig
            {
                Id = calId,
                Name = "Work",
                Url = "webcal://example.com/work.ics",
                IsEnabled = true,
                CustomUpcomingColorHex = "#FF9800"
            });

            List<TimelineEvent> enabledEvents = svc2.GetEventsForDate(new DateTime(2026, 5, 10), cfg);
            AssertEqual(enabledEvents.Count, 1, "offline cached event count when enabled");
            AssertEqual(enabledEvents[0].CustomUpcomingColorHex, "#FF9800", "custom calendar color preserved");

            cfg.Calendars[0].IsEnabled = false;
            List<TimelineEvent> disabledEvents = svc2.GetEventsForDate(new DateTime(2026, 5, 10), cfg);
            AssertEqual(disabledEvents.Count, 0, "offline cached event count when calendar disabled");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                }
            }
        }
    }

    private static void TestSettingsWindowInstantiation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TaskbarTimelineUiTests_" + Guid.NewGuid().ToString("N"));
        Exception? threadEx = null;

        var staThread = new Thread(() =>
        {
            try
            {
                using var cfgSvc = new ConfigService(tempDir, enableFileWatcher: false);
                using var calSvc = new IcsCalendarService(Path.Combine(tempDir, "cache.json"));
                AppConfig cfg = cfgSvc.Load();

                cfg.Language = LocalizationService.AutoLanguage;
                var winAuto = new SettingsWindow(cfg, cfgSvc, calSvc);
                winAuto.Close();

                cfg.Language = LocalizationService.DefaultLanguage;
                var winEn = new SettingsWindow(cfg, cfgSvc, calSvc);
                AssertDefaultCalendarsTab(winEn);
                AssertSaveCancelDirtyVisibility(winEn);
                AssertComboDisplaysLabel(winEn);
                winEn.Close();

                cfg.Language = LocalizationService.RussianLanguage;
                var winRu = new SettingsWindow(cfg, cfgSvc, calSvc);
                AssertDefaultCalendarsTab(winRu);
                AssertSaveCancelDirtyVisibility(winRu);
                AssertComboDisplaysLabel(winRu);
                winRu.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                LocalizationService.SetLanguage(LocalizationService.AutoLanguage);
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        if (Directory.Exists(tempDir))
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }

        if (threadEx is not null)
        {
            throw new InvalidOperationException("SettingsWindow STA instantiation threw: " + threadEx.Message, threadEx);
        }
    }

    private static void AssertDefaultCalendarsTab(SettingsWindow win)
    {
        var navCalendars = win.FindName("NavCalendars") as System.Windows.Controls.RadioButton
            ?? throw new InvalidOperationException("Missing NavCalendars.");
        var pageCalendars = win.FindName("PageCalendars") as System.Windows.Controls.StackPanel
            ?? throw new InvalidOperationException("Missing PageCalendars.");

        Assert(navCalendars.IsChecked == true, "NavCalendars must be checked by default");
        AssertEqual(pageCalendars.Visibility, System.Windows.Visibility.Visible, "PageCalendars must be visible by default");
    }

    private static void AssertSaveCancelDirtyVisibility(SettingsWindow win)
    {
        var saveBtn = win.FindName("SaveBtn") as System.Windows.Controls.Button
            ?? throw new InvalidOperationException("Missing SaveBtn.");
        var cancelBtn = win.FindName("CancelBtn") as System.Windows.Controls.Button
            ?? throw new InvalidOperationException("Missing CancelBtn.");
        var glowCheck = win.FindName("EnableGlowCheck") as System.Windows.Controls.CheckBox
            ?? throw new InvalidOperationException("Missing EnableGlowCheck.");

        AssertEqual(saveBtn.Visibility, System.Windows.Visibility.Collapsed, "SaveBtn must be collapsed initially");
        AssertEqual(cancelBtn.Visibility, System.Windows.Visibility.Collapsed, "CancelBtn must be collapsed initially");

        bool originalState = glowCheck.IsChecked == true;
        glowCheck.IsChecked = !originalState;
        AssertEqual(saveBtn.Visibility, System.Windows.Visibility.Visible, "SaveBtn must become visible after modification");
        AssertEqual(cancelBtn.Visibility, System.Windows.Visibility.Visible, "CancelBtn must become visible after modification");

        glowCheck.IsChecked = originalState;
        AssertEqual(saveBtn.Visibility, System.Windows.Visibility.Collapsed, "SaveBtn must collapse when reverted");
        AssertEqual(cancelBtn.Visibility, System.Windows.Visibility.Collapsed, "CancelBtn must collapse when reverted");
    }

    private static void AssertComboDisplaysLabel(SettingsWindow win)
    {
        string[] comboNames =
        {
            "DisplayModeCombo",
            "IdlePriorityCombo",
            "TickAlignmentCombo",
            "HourLabelStepCombo",
            "LanguageCombo",
            "TimeZoneCombo",
            "FullscreenCombo"
        };

        foreach (string name in comboNames)
        {
            var combo = win.FindName(name) as System.Windows.Controls.ComboBox
                ?? throw new InvalidOperationException($"Missing ComboBox '{name}'.");
            AssertEqual(combo.DisplayMemberPath, "Label", $"{name}.DisplayMemberPath");
            string selectedText = combo.SelectedItem?.ToString() ?? string.Empty;
            Assert(!selectedText.Contains("ComboOption", StringComparison.Ordinal), $"{name}.SelectedItem.ToString() must return label, got '{selectedText}'");
        }
    }

    private static void TestLocalizationDefaultsAndSwitching()
    {
        try
        {
            AppConfig def = AppConfig.CreateDefault();
            AssertEqual(def.Language, "Auto", "default language must be Auto");
            AssertEqual(LocalizationService.NormalizeLanguage("auto"), "Auto", "auto normalized");
            AssertEqual(LocalizationService.NormalizeLanguage(null), "Auto", "null normalized to Auto");
            AssertEqual(LocalizationService.NormalizeLanguage("RU"), "ru", "RU normalized");
            AssertEqual(LocalizationService.NormalizeLanguage("EN"), "en", "EN normalized");
            AssertEqual(LocalizationService.NormalizeLanguage("fr"), "en", "unknown normalized to en");

            AssertEqual(LocalizationService.ResolveEffectiveLanguage("Auto", new CultureInfo("ru-RU")), "ru", "Auto + ru-RU -> ru");
            AssertEqual(LocalizationService.ResolveEffectiveLanguage("Auto", new CultureInfo("en-US")), "en", "Auto + en-US -> en");
            AssertEqual(LocalizationService.ResolveEffectiveLanguage("Auto", new CultureInfo("de-DE")), "en", "Auto + de-DE -> en");
            AssertEqual(LocalizationService.ResolveEffectiveLanguage("ru", new CultureInfo("en-US")), "ru", "Explicit ru overrides en-US");
            AssertEqual(LocalizationService.ResolveEffectiveLanguage("en", new CultureInfo("ru-RU")), "en", "Explicit en overrides ru-RU");

            var enKeys = new HashSet<string>(LocalizationService.GetAllKeys("en"), StringComparer.Ordinal);
            var ruKeys = new HashSet<string>(LocalizationService.GetAllKeys("ru"), StringComparer.Ordinal);
            Assert(enKeys.SetEquals(ruKeys), "EN and RU localization dictionaries must have identical key sets");

            int firedCount = 0;
            void OnChanged(object? s, EventArgs e) => firedCount++;
            LocalizationService.LanguageChanged += OnChanged;
            try
            {
                LocalizationService.SetLanguage("en");
                string enSave = LocalizationService.Get("BtnSave");
                AssertEqual(enSave, "Save", "EN BtnSave");

                LocalizationService.SetLanguage("ru");
                AssertEqual(LocalizationService.Get("BtnSave"), "Сохранить", "RU BtnSave");
                Assert(firedCount >= 1, "LanguageChanged must fire on switch");

                LocalizationService.SetLanguage("en");
                AssertEqual(LocalizationService.Get("BtnSave"), "Save", "restored EN BtnSave");
            }
            finally
            {
                LocalizationService.LanguageChanged -= OnChanged;
            }
        }
        finally
        {
            LocalizationService.SetLanguage(LocalizationService.AutoLanguage);
        }
    }

    private static void TestAppPathsLayout()
    {
        string baseDir = AppPaths.BaseDirectory;
        Assert(!string.IsNullOrWhiteSpace(baseDir), "BaseDirectory must not be empty");
        AssertEqual(AppPaths.ConfigDirectory, Path.Combine(baseDir, "config"), "ConfigDirectory under BaseDirectory");
        AssertEqual(AppPaths.LogsDirectory, Path.Combine(baseDir, "logs"), "LogsDirectory under BaseDirectory");
        AssertEqual(AppPaths.ConfigFilePath, Path.Combine(baseDir, "config", "config.json"), "ConfigFilePath");
        AssertEqual(AppPaths.CacheFilePath, Path.Combine(baseDir, "config", "cache.json"), "CacheFilePath");
        AssertEqual(AppPaths.ErrorLogPath, Path.Combine(baseDir, "logs", "error.log"), "ErrorLogPath");
    }

    private static void TestYandexStyleRecurringAndSingleSync()
    {
        const string yandexIcs = """
            BEGIN:VCALENDAR
            X-WR-TIMEZONE:Asia/Ho_Chi_Minh
            BEGIN:VTIMEZONE
            TZID:Europe/Moscow
            BEGIN:STANDARD
            TZOFFSETTO:+0300
            END:STANDARD
            END:VTIMEZONE
            BEGIN:VEVENT
            UID:yandex-weekly-1
            SUMMARY:Weekly Sync
            DTSTART;TZID=Europe/Moscow:20230911T140000
            DTEND;TZID=Europe/Moscow:20230911T145500
            RRULE:FREQ=WEEKLY;BYDAY=MO;INTERVAL=1
            EXDATE;TZID=Europe/Moscow:20261207T140000
            END:VEVENT
            BEGIN:VEVENT
            UID:yandex-weekly-1
            RECURRENCE-ID;TZID=Europe/Moscow:20261214T140000
            SUMMARY:Weekly Sync (Rescheduled)
            DTSTART;TZID=Europe/Moscow:20261214T140000
            DTEND;TZID=Europe/Moscow:20261214T145500
            END:VEVENT
            END:VCALENDAR
            """;

        TimeZoneInfo bangkokTz = AppConfig.ResolveTimeZone("Asia/Bangkok");
        List<TimelineEvent> dec14 = IcsParser.ParseEventsForDate(yandexIcs, "ya", null, new DateTime(2026, 12, 14), bangkokTz);
        AssertEqual(dec14.Count, 1, "Yandex Dec 14 count");
        AssertEqual(dec14[0].Title, "Weekly Sync (Rescheduled)", "Yandex override title");
        AssertEqual(dec14[0].TimeRangeLabel(bangkokTz), "18:00\u201318:55", "14:00 MSK -> 18:00 ICT");

        string tempDir = Path.Combine(Path.GetTempPath(), "TaskbarTimelineSyncTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            string cachePath = Path.Combine(tempDir, "cache.json");
            var handler = new StubHttpHandler(req =>
            {
                string body = req.RequestUri!.AbsoluteUri.Contains("embed", StringComparison.OrdinalIgnoreCase)
                    ? "<html><body>Yandex Calendar Embed</body></html>"
                    : yandexIcs;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/calendar")
                };
            });

            using var svc = new IcsCalendarService(cachePath, handler);
            int updatedEvents = 0;
            svc.CalendarsUpdated += (_, _) => updatedEvents++;

            var htmlCal = new CalendarSourceConfig { Id = "html", Name = "Embed", Url = "https://calendar.yandex.ru/embed/month" };
            IcsCalendarService.TestCalendarResult htmlRes = svc.SyncSingleCalendarAsync(htmlCal, bangkokTz).GetAwaiter().GetResult();
            Assert(!htmlRes.Success, "HTML embed link must fail validation");

            var icsCal = new CalendarSourceConfig { Id = "ya", Name = "Yandex", Url = "https://calendar.yandex.ru/export/ics.xml?private_token=demo" };
            IcsCalendarService.TestCalendarResult icsRes = svc.SyncSingleCalendarAsync(icsCal, bangkokTz).GetAwaiter().GetResult();
            Assert(icsRes.Success, "Valid Yandex iCal link must succeed");
            Assert(updatedEvents >= 1, "CalendarsUpdated must fire after SyncSingleCalendarAsync");

            AppConfig cfg = AppConfig.CreateDefault();
            cfg.TimeZoneId = "Asia/Bangkok";
            cfg.Calendars.Add(icsCal);
            List<TimelineEvent> cachedEvents = svc.GetEventsForDate(new DateTime(2026, 12, 14), cfg);
            AssertEqual(cachedEvents.Count, 1, "GetEventsForDate immediately returns synced event");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    private static void TestMaximizedWindowCoverageHelpers()
    {
        // Full work-area window -> true
        Assert(MaximizedWindowMonitorService.IsBoundsCoveringWorkArea(0, 0, 1920, 1032, 0, 0, 1920, 1032),
            "exact work area must be detected as covering");

        // Floating smaller window -> false
        Assert(!MaximizedWindowMonitorService.IsBoundsCoveringWorkArea(100, 100, 1200, 800, 0, 0, 1920, 1032),
            "floating smaller window must not cover work area");

        // Single half-screen snapped window -> 0.5 coverage (< 0.90)
        double halfCoverage = MaximizedWindowMonitorService.ComputeMergedCoverageRatio(
            new[] { (0, 960) },
            0,
            1920);
        Assert(Math.Abs(halfCoverage - 0.5) < 1e-6, "half-screen window coverage must be 0.5");

        // Side-by-side snapped windows -> >= 0.98 coverage (>= 0.90)
        double snapCoverage = MaximizedWindowMonitorService.ComputeMergedCoverageRatio(
            new[] { (0, 960), (960, 1920) },
            0,
            1920);
        Assert(snapCoverage >= 0.98, "two side-by-side snapped windows must cover >= 0.98 of width");
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
