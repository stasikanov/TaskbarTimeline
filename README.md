# TaskbarTimeline

![Uploading image.png…]()

Минималистичная утилита для Windows 11 (.NET 8 / WPF), отображающая 24-часовую шкалу событий дня из iCalendar (`.ics` / `webcal://`) непосредственно над панелью задач.

A minimalist Windows 11 desktop utility (.NET 8 / WPF) that docks directly above the taskbar and visualizes your 24-hour daily schedule from iCalendar (`.ics` / `webcal://`) feeds.

## Features
- **Taskbar Docking (`ABE_BOTTOM`):** Uses `SHAppBarMessage` on the primary monitor (reserves WorkArea in Idle) and per-monitor DPI positioning on secondary monitors (`Primary only` or `All monitors`).
- **Smart Idle & Hover States:**
  - Transparent Idle track over the clean desktop that automatically turns opaque in your Windows 11 taskbar color when a window is maximized or snapped across the work area (or stays permanently opaque via `AlwaysOpaqueIdleTrack`).
  - Smooth Hover expansion with hourly ticks (`00..24`), 6-hour hierarchy, optional hour labels, 1–3 lane overlap clustering, two-line event cards (`HH:MM–HH:MM` + title), and an inspector tooltip.
- **Event States:** Past, Upcoming, and Active (with configurable pre-start trigger `-N` seconds before `DTSTART`).
- **Built-in RFC 5545 `.ics` Engine:** Zero external NuGet dependencies. Supports `VEVENT`, `VTIMEZONE` / `TZID`, `DURATION`, `RRULE` (`DAILY` / `WEEKLY` / `MONTHLY` / `YEARLY`), `EXDATE`, `RECURRENCE-ID`, DST transitions, offline `cache.json`, and periodic sync.
- **Native Windows 11 Settings UI:** Dark mode DWM title bar, ClearType system fonts, dynamic Windows accent color, live preview, Save/Cancel dirty state, and automatic `Auto` / `en` / `ru` localization.
- **Portable Layout:** Stores `config/config.json`, `config/cache.json`, and `logs/error.log` alongside the executable.

## Build, Test, & Publish

```powershell
# Build (Release)
dotnet build TaskbarTimeline.csproj -c Release

# Run automated test suite
dotnet run --project Tests\TaskbarTimeline.Tests\TaskbarTimeline.Tests.csproj -c Release

# Publish portable single-file executable (framework-dependent)
dotnet publish TaskbarTimeline.csproj -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false -o publish/portable

# Or self-contained single-file executable
dotnet publish TaskbarTimeline.csproj -c Release -r win-x64 -p:PublishSingleFile=true --self-contained true -o publish/portable-selfcontained
```
