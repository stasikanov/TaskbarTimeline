using System.Globalization;

namespace TaskbarTimeline.Services;

public static class LocalizationService
{
    public const string AutoLanguage = "Auto";
    public const string DefaultLanguage = "en";
    public const string RussianLanguage = "ru";

    private static string _currentSetting = AutoLanguage;
    private static string _currentLanguage = ResolveEffectiveLanguage(AutoLanguage);

    public static string CurrentLanguageSetting => _currentSetting;
    public static string CurrentLanguage => _currentLanguage;

    public static event EventHandler? LanguageChanged;

    private static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["TraySettings"] = "Settings (Designer)...",
        ["TraySyncNowWithTime"] = "Sync calendars now (last: {0})",
        ["TrayNever"] = "never",
        ["TrayHide"] = "Temporarily hide",
        ["TrayShow"] = "Show",
        ["TrayExit"] = "Exit",

        ["SettingsTitle"] = "TaskbarTimeline — Settings & Designer",
        ["AppTitleSettings"] = "TaskbarTimeline Settings",
        ["TabCalendars"] = "Calendars",
        ["TabIdleMode"] = "Idle Mode",
        ["TabHoverMode"] = "Hover Mode",
        ["TabEventsCursor"] = "Events & Cursor",
        ["TabGeneralSystem"] = "General & System",
        ["TabTrackTaskbar"] = "Track & Taskbar",
        ["TabEventsScaling"] = "Events & Scaling",
        ["TabTicksLabels"] = "Ticks & Labels",
        ["TabCursorHover"] = "Cursor & Hover",
        ["TabCalendarsSystem"] = "Calendars & System",
        ["TitleSyncNowCard"] = "Calendar synchronization",
        ["CardTimeMarkerTitle"] = "Current time cursor",

        ["DescDisplayMode"] = "Show the timeline bar only on the primary monitor or across all connected displays.",
        ["DescMatchTaskbarColor"] = "Automatically sample the Windows 11 taskbar theme and accent color from the system.",
        ["DescTaskbarColor"] = "Custom base HEX color used when automatic taskbar matching is disabled or as a fallback.",
        ["DescTrackOpacity"] = "Opacity of the custom background track line (used when Windows taskbar matching is disabled).",
        ["DescHoverBgOpacity"] = "Opacity of the expanded Hover panel backdrop.",
        ["DescMatchHoverColorToTaskbar"] = "Automatically match the expanded Hover backdrop to the Windows 11 taskbar theme and accent.",
        ["DescHoverBgColor"] = "HEX color of the expanded Hover backdrop when Windows taskbar matching is disabled.",
        ["DescIdleTrackHeight"] = "Height of the resting bar in Idle. At 4 px or higher, event pills gain vertical inner padding.",
        ["DescTaskbarOffsetY"] = "Vertical gap in pixels between the top edge of the taskbar and the timeline bar.",
        ["DescShowTrackInIdle"] = "Render the background track line across the 24-hour span while in Idle.",
        ["DescAlwaysOpaqueIdleTrack"] = "When disabled, the Idle track is transparent over the desktop and automatically turns opaque in taskbar color whenever a window is maximized.",
        ["DescEnableGlow"] = "Add a soft luminous halo around active events and the current-time cursor.",

        ["DescPastEvents"] = "Completed events earlier today. Kept subtle so upcoming schedule stands out.",
        ["DescUpcomingEvents"] = "Scheduled events later today before their pre-start trigger.",
        ["DescActiveEvents"] = "Currently running events or events starting within the pre-trigger window.",
        ["DescPreStartSec"] = "Switch an upcoming event to Active this many seconds before its DTSTART.",
        ["DescActiveShapeAccent"] = "Make the active event slightly taller inside the Idle track when rounded pill inset is enabled.",
        ["DescProportionalIdleInset"] = "Add top/bottom inset and rounded corners to event pills when Idle height >= 4 px.",
        ["DescStackOverlapsInHover"] = "Split overlapping events into 2–3 lanes inside their cluster while keeping solo events full height.",
        ["DescIdleOverlapPriority"] = "Choose which event state draws on top when events overlap on the thin Idle strip.",

        ["DescShowHourlyTicks"] = "Display 24-hour division ticks (00..24) inside the expanded Hover bar.",
        ["DescHierarchical6hTicks"] = "Make 00, 06, 12, 18, and 24 hour marks taller and more prominent.",
        ["DescTickAlignment"] = "Align hourly tick marks to the center, bottom edge, or top edge of the Hover bar.",
        ["DescTickColor"] = "Color of the hourly tick marks.",
        ["DescTickOpacity"] = "Opacity of standard hourly tick marks.",
        ["DescTickBaseHeight"] = "Base height of regular hourly tick marks in pixels.",
        ["DescShowHourLabels"] = "Show monospace hour labels alongside tick marks in Hover.",
        ["DescHourLabelStep"] = "Interval in hours between visible hour labels.",

        ["DescShowTimeMarker"] = "Display the vertical current-time indicator across the 24-hour scale.",
        ["DescAdaptiveTimeMarkerColor"] = "Automatically pick black or white for maximum contrast over the wallpaper or taskbar.",
        ["DescTimeMarkerColor"] = "Color of the current-time cursor line.",
        ["DescTimeMarkerWidth"] = "Thickness of the current-time cursor line in pixels.",
        ["DescTimeMarkerHoverInset"] = "Top and bottom inset of the current-time cursor inside the expanded Hover bar.",
        ["DescHoverHeight"] = "Expanded height of the timeline panel when hovered.",
        ["DescHoverDelay"] = "Delay before expanding on hover to avoid accidental triggers near tray icons.",
        ["DescLeaveDelay"] = "Delay before collapsing after the cursor leaves the expanded bar.",
        ["DescMinEventWidth"] = "Minimum rendered width so brief 5–15 minute events remain visible.",
        ["DescAvoidCuttingCardText"] = "Interrupt the vertical time marker around event cards so card text stays legible.",
        ["DescEnableInspectorTooltip"] = "Show a floating inspector card with full time, status, calendar, and title on hover.",

        ["DescSubscriptions"] = "Add public or private iCal (.ics / webcal://) calendar feeds.",
        ["DescLanguage"] = "Switch interface language immediately without restarting.",
        ["DescTimeZone"] = "Time zone used to map the 00:00–24:00 scale and convert event times.",
        ["DescSyncInterval"] = "Background refresh interval in minutes for all enabled calendar feeds.",
        ["DescFullscreen"] = "How the timeline behaves when a fullscreen game, video, or presentation is active.",
        ["DescAutostart"] = "Launch TaskbarTimeline automatically when signing in to Windows.",

        ["ConfirmResetTitle"] = "Reset settings",
        ["ConfirmResetMessage"] = "Reset all visual and behavior settings to defaults? Your calendar list will be kept.",

        ["HeaderTrackTaskbar"] = "Track & Taskbar Docking",
        ["LabelDisplayMode"] = "Display on monitors:",
        ["MonitorPrimaryOnly"] = "Primary monitor only",
        ["MonitorAllMonitors"] = "All monitors",
        ["CheckMatchTaskbarColor"] = "Match Windows 11 taskbar color automatically",
        ["LabelTaskbarColor"] = "Base taskbar / track color:",
        ["LabelTrackOpacity"] = "Track opacity:",
        ["LabelHoverBgOpacity"] = "Hover backdrop opacity:",
        ["CheckMatchHoverColorToTaskbar"] = "Match Hover background to Windows 11 taskbar",
        ["LabelHoverBgColor"] = "Custom Hover background color:",
        ["LabelIdleTrackHeight"] = "Idle track height (1–12 px):",
        ["LabelTaskbarOffsetY"] = "Taskbar vertical offset Y (0–40 px):",
        ["CheckShowTrackInIdle"] = "Show background track line in Idle",
        ["CheckAlwaysOpaqueIdleTrack"] = "Always opaque Idle track background",
        ["CheckEnableGlow"] = "Soft glow effect on active elements",

        ["HeaderEventsScaling"] = "Event States & Scaling",
        ["CardPastTitle"] = "Past events",
        ["CardUpcomingTitle"] = "Upcoming events",
        ["CardActiveTitle"] = "Active / Pre-trigger events",
        ["CheckVisible"] = "Visible",
        ["LabelColor"] = "Color:",
        ["LabelOpacity"] = "Opacity:",
        ["LabelPreStartSec"] = "Pre-start trigger before DTSTART (0–300 sec):",
        ["CheckActiveShapeAccent"] = "Expand active pill inside Idle track (>= 4 px)",
        ["CheckProportionalIdleInset"] = "Proportional rounded pill inset in Idle (>= 4 px)",
        ["CheckStackOverlapsInHover"] = "Stack overlapping events into lanes in Hover (2–3 rows)",
        ["LabelIdleOverlapPriority"] = "Idle overlap draw priority:",
        ["PriorityActiveFirst"] = "Active > Upcoming > Past",
        ["PriorityPastFirst"] = "Past > Upcoming > Active",

        ["HeaderTicksLabels"] = "Hourly Ticks & Hour Labels (Hover)",
        ["CheckShowHourlyTicks"] = "Show hourly ticks (0..24) in Hover",
        ["CheckHierarchical6hTicks"] = "Emphasize every 6 hours (00, 06, 12, 18, 24)",
        ["LabelTickAlignment"] = "Vertical tick alignment:",
        ["TickAlignCenter"] = "Center (floating inside Hover)",
        ["TickAlignBottom"] = "Bottom edge",
        ["TickAlignTop"] = "Top edge",
        ["LabelTickColor"] = "Tick color:",
        ["LabelTickOpacity"] = "Tick opacity:",
        ["LabelTickBaseHeight"] = "Base tick height (4–24 px):",
        ["CheckShowHourLabels"] = "Show hour numbers in Hover",
        ["LabelHourLabelStep"] = "Hour label step:",
        ["Step1h"] = "Every 1 hour (00, 01...)",
        ["Step3h"] = "Every 3 hours (00:00, 03:00...)",
        ["Step6h"] = "Every 6 hours (00:00, 06:00, 12:00, 18:00)",

        ["HeaderCursorHover"] = "Current Time Cursor & Hover Cards",
        ["CheckShowTimeMarker"] = "Show current time vertical line",
        ["CheckAdaptiveTimeMarkerColor"] = "Adaptive cursor color (auto contrast)",
        ["LabelTimeMarkerColor"] = "Time marker color:",
        ["LabelTimeMarkerWidth"] = "Time marker width (1–5 px):",
        ["LabelTimeMarkerHoverInset"] = "Hover vertical inset (0–5 px):",
        ["LabelHoverHeight"] = "Expanded Hover height (32–120 px):",
        ["LabelHoverDelay"] = "Hover expand delay (0–600 ms):",
        ["LabelLeaveDelay"] = "Hover collapse delay (0–1000 ms):",
        ["LabelMinEventWidth"] = "Min event segment width (1–20 px):",
        ["CheckAvoidCuttingCardText"] = "Prevent time marker from cutting across card text",
        ["CheckEnableInspectorTooltip"] = "Show inspector tooltip on card hover",

        ["HeaderSubscriptions"] = "ICS / webcal calendar subscriptions",
        ["ColCalShow"] = "On",
        ["ColCalName"] = "Name",
        ["ColCalUrl"] = "ICS / webcal URL",
        ["TipToggleCalendar"] = "Show/hide calendar",
        ["TipCalendarName"] = "Calendar name",
        ["TipCalendarUrl"] = "ICS or webcal:// URL",
        ["TipNewCalName"] = "Name (e.g. Work)",
        ["TipNewCalUrl"] = "https://... or webcal://...",
        ["BtnTest"] = "Test",
        ["BtnDelete"] = "Delete",
        ["BtnAdd"] = "+ Add",
        ["BtnSyncNow"] = "Sync now",
        ["DefaultCalendarName"] = "Calendar",
        ["MsgEnterCalendarUrl"] = "Enter a calendar URL (.ics or webcal://).",
        ["LabelLanguage"] = "Language:",
        ["LanguageAutoOption"] = "Auto from Windows (Auto)",
        ["LabelTimeZone"] = "Time zone:",
        ["TimeZoneLocalOption"] = "Local (System Time Zone)",
        ["LabelSyncInterval"] = "Sync interval (min, 1–1440):",
        ["CheckAutostart"] = "Start automatically with Windows",
        ["LabelFullscreen"] = "Fullscreen behavior:",
        ["FsSendToBottomThenHide"] = "Send to bottom, otherwise hide",
        ["FsAlwaysHide"] = "Always hide",
        ["FsIgnore"] = "Ignore",

        ["BtnResetDefaults"] = "Reset to defaults",
        ["BtnOpenConfigFolder"] = "Open config.json folder",
        ["CheckPreviewHover"] = "Pin Hover preview",
        ["BtnCancel"] = "Cancel",
        ["BtnSave"] = "Save",
        ["StatusReady"] = "Ready",
        ["StatusChecking"] = "Checking...",
        ["StatusSynced"] = "Synced",
        ["StatusSaved"] = "Saved",
        ["StatusErrorFmt"] = "Error: {0}",
        ["StatusSyncing"] = "Status: syncing...",
        ["StatusLastSyncFmt"] = "Last sync: {0} ({1})",

        ["SyncWaiting"] = "Waiting for sync",
        ["SyncNoActiveCalendars"] = "No active calendars",
        ["SyncCacheLoaded"] = "Cache loaded",
        ["SyncOkFmt"] = "OK ({0}/{1})",
        ["SyncPartialFmt"] = "Partial: {0} OK, {1} errors",
        ["TestInvalidUrl"] = "Invalid URL (expected https:// or webcal://)",
        ["TestNoVCalendar"] = "Response is not an iCal (.ics) feed (HTML page returned? Use the Export -> iCal link)",
        ["TestSuccessFmt"] = "Success: events today — {0}",
        ["TestErrorFmt"] = "Error: {0}",
        ["UntitledEvent"] = "(Untitled)",
        ["StatePast"] = "Past",
        ["StateActive"] = "Active / Pre-trigger",
        ["StateUpcoming"] = "Upcoming",
        ["InspectorOverlaps"] = "Overlaps with another event"
    };

    private static readonly IReadOnlyDictionary<string, string> Russian = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["TraySettings"] = "Настройки (Конструктор)...",
        ["TraySyncNowWithTime"] = "Обновить календари сейчас (последн.: {0})",
        ["TrayNever"] = "нет",
        ["TrayHide"] = "Временно скрыть",
        ["TrayShow"] = "Показать",
        ["TrayExit"] = "Выход",

        ["SettingsTitle"] = "TaskbarTimeline — Настройки и конструктор",
        ["AppTitleSettings"] = "Параметры TaskbarTimeline",
        ["TabCalendars"] = "Календари",
        ["TabIdleMode"] = "Режим покоя (Idle)",
        ["TabHoverMode"] = "Раскрытый режим (Hover)",
        ["TabEventsCursor"] = "События и курсор",
        ["TabGeneralSystem"] = "Общие и система",
        ["TabTrackTaskbar"] = "Трек и панель задач",
        ["TabEventsScaling"] = "События и масштаб",
        ["TabTicksLabels"] = "Засечки и подписи",
        ["TabCursorHover"] = "Курсор времени и Hover",
        ["TabCalendarsSystem"] = "Календари и система",
        ["TitleSyncNowCard"] = "Синхронизация календарей",
        ["CardTimeMarkerTitle"] = "Курсор текущего времени",

        ["DescDisplayMode"] = "Показывать полосу таймлайна только на основном мониторе или на всех подключённых экранах.",
        ["DescMatchTaskbarColor"] = "Автоматически определять цвет и тему панели задач Windows 11 из системы.",
        ["DescTaskbarColor"] = "Базовый HEX-цвет трека и подложки, если автоподбор отключён или недоступен.",
        ["DescTrackOpacity"] = "Прозрачность пользовательской линии трека (применяется, когда автоподбор под панель задач выключен).",
        ["DescHoverBgOpacity"] = "Прозрачность подложки раскрытой панели в состоянии Hover.",
        ["DescMatchHoverColorToTaskbar"] = "Автоматически подбирать цвет раскрытой панели Hover под тему и акцент панели задач.",
        ["DescHoverBgColor"] = "Пользовательский HEX-цвет подложки Hover, когда автоподбор под панель задач выключен.",
        ["DescIdleTrackHeight"] = "Высота полосы в покое. При толщине от 4 px маркеры событий получают внутренние отступы.",
        ["DescTaskbarOffsetY"] = "Вертикальный отступ в пикселях между верхним краем панели задач и полосой.",
        ["DescShowTrackInIdle"] = "Отображать фоновую линию трека по всей ширине в состоянии покоя.",
        ["DescAlwaysOpaqueIdleTrack"] = "Когда выключено — трек прозрачен над чистым рабочим столом и автоматически становится непрозрачным в цвет панели задач при разворачивании любого окна на весь экран.",
        ["DescEnableGlow"] = "Мягкое свечение вокруг активных событий и линии текущего времени.",

        ["DescPastEvents"] = "Завершившиеся события текущего дня. Приглушены, чтобы не отвлекать внимание.",
        ["DescUpcomingEvents"] = "Предстоящие события дня до срабатывания пре-триггера.",
        ["DescActiveEvents"] = "Идущие сейчас события или события, до начала которых осталось не больше пре-триггера.",
        ["DescPreStartSec"] = "За сколько секунд до начала (DTSTART) событие переходит в статус Active.",
        ["DescActiveShapeAccent"] = "Делать активное событие чуть выше внутри трека Idle при включённом авто-отступе пилюль.",
        ["DescProportionalIdleInset"] = "Автоматические отступы сверху/снизу и скругление пилюль при Idle >= 4 px.",
        ["DescStackOverlapsInHover"] = "Раскладывать пересекающиеся события в 2–3 ряда внутри кластера, сохраняя одиночные на всю высоту.",
        ["DescIdleOverlapPriority"] = "Какой статус рисуется поверх остальных при наложении событий в режиме Idle.",

        ["DescShowHourlyTicks"] = "Отображать часовые деления (00..24) внутри раскрытой области Hover.",
        ["DescHierarchical6hTicks"] = "Увеличивать высоту и контрастность засечек каждые 6 часов (00, 06, 12, 18, 24).",
        ["DescTickAlignment"] = "Вертикальное положение часовых засечек в панели Hover.",
        ["DescTickColor"] = "Цвет часовых засечек.",
        ["DescTickOpacity"] = "Прозрачность обычных часовых засечек.",
        ["DescTickBaseHeight"] = "Базовая высота обычной часовой засечки в пикселях.",
        ["DescShowHourLabels"] = "Показывать моноширинные подписи часов рядом с засечками в Hover.",
        ["DescHourLabelStep"] = "Шаг в часах для отображения числовых подписей.",

        ["DescShowTimeMarker"] = "Показывать вертикальную линию текущего времени на 24-часовой шкале.",
        ["DescAdaptiveTimeMarkerColor"] = "Автоматически выбирать чёрный или белый цвет для контраста на обоях и панели задач.",
        ["DescTimeMarkerColor"] = "Цвет вертикального курсора текущего времени.",
        ["DescTimeMarkerWidth"] = "Толщина линии текущего времени в пикселях.",
        ["DescTimeMarkerHoverInset"] = "Отступ курсора текущего времени сверху и снизу внутри раскрытой панели Hover.",
        ["DescHoverHeight"] = "Высота раскрытой области при наведении курсора на полосу.",
        ["DescHoverDelay"] = "Задержка перед раскрытием, чтобы полоса не открывалась при случайном пролёте мыши.",
        ["DescLeaveDelay"] = "Задержка перед сворачиванием после ухода курсора с полосы.",
        ["DescMinEventWidth"] = "Минимальная ширина сегмента, чтобы короткие 5–15-минутные встречи не пропадали.",
        ["DescAvoidCuttingCardText"] = "Прерывать вертикальную линию времени в области карточек, чтобы не перечеркивать текст.",
        ["DescEnableInspectorTooltip"] = "Показывать всплывающий инспектор с полным названием, временем и статусом при наведении на карточку.",

        ["DescSubscriptions"] = "Добавление ссылок на календари в формате iCal (.ics / webcal://).",
        ["DescLanguage"] = "Мгновенное переключение языка интерфейса без перезапуска программы.",
        ["DescTimeZone"] = "Часовой пояс для расчёта шкалы 00:00–24:00 и пересчёта событий из .ics.",
        ["DescSyncInterval"] = "Интервал автоматической фоновой синхронизации включённых календарей (в минутах).",
        ["DescFullscreen"] = "Поведение полосы при запуске игр, видео или презентаций в полноэкранном режиме.",
        ["DescAutostart"] = "Автоматически запускать TaskbarTimeline при входе в Windows.",

        ["ConfirmResetTitle"] = "Сброс настроек",
        ["ConfirmResetMessage"] = "Сбросить все настройки оформления и поведения на значения по умолчанию? Список календарей сохранится.",

        ["HeaderTrackTaskbar"] = "Трек и стыковка с панелью задач",
        ["LabelDisplayMode"] = "Отображать на экранах:",
        ["MonitorPrimaryOnly"] = "Только основной экран",
        ["MonitorAllMonitors"] = "На всех экранах",
        ["CheckMatchTaskbarColor"] = "Подстраивать цвет под панель задач Windows 11",
        ["LabelTaskbarColor"] = "Базовый цвет панели / трека:",
        ["LabelTrackOpacity"] = "Прозрачность линии трека:",
        ["LabelHoverBgOpacity"] = "Прозрачность подложки Hover:",
        ["CheckMatchHoverColorToTaskbar"] = "Подстраивать фон Hover под панель задач Windows 11",
        ["LabelHoverBgColor"] = "Цвет фона Hover:",
        ["LabelIdleTrackHeight"] = "Толщина полосы Idle (1–12 px):",
        ["LabelTaskbarOffsetY"] = "Отступ Y от панели задач (0–40 px):",
        ["CheckShowTrackInIdle"] = "Показывать фоновую линию трека в Idle",
        ["CheckAlwaysOpaqueIdleTrack"] = "Всегда непрозрачный фон трека в Idle",
        ["CheckEnableGlow"] = "Эффект свечения активных элементов",

        ["HeaderEventsScaling"] = "Состояния событий и масштабирование",
        ["CardPastTitle"] = "Прошедшие события (Past)",
        ["CardUpcomingTitle"] = "Будущие события (Upcoming)",
        ["CardActiveTitle"] = "Активные / Пре-триггер (Active)",
        ["CheckVisible"] = "Отображать",
        ["LabelColor"] = "Цвет:",
        ["LabelOpacity"] = "Прозрачность:",
        ["LabelPreStartSec"] = "Пре-триггер до начала DTSTART (0–300 сек):",
        ["CheckActiveShapeAccent"] = "Увеличивать активную пилюлю внутри трека Idle (>= 4 px)",
        ["CheckProportionalIdleInset"] = "Авто-отступ пилюль сверху/снизу в Idle (>= 4 px)",
        ["CheckStackOverlapsInHover"] = "Раскладывать пересечения в Hover (2–3 ряда)",
        ["LabelIdleOverlapPriority"] = "Приоритет наложений в Idle:",
        ["PriorityActiveFirst"] = "Active > Upcoming > Past",
        ["PriorityPastFirst"] = "Past > Upcoming > Active",

        ["HeaderTicksLabels"] = "Часовые засечки и подписи часов (Hover)",
        ["CheckShowHourlyTicks"] = "Отображать часовые засечки (0..24) в Hover",
        ["CheckHierarchical6hTicks"] = "Выделять каждые 6 часов (00, 06, 12, 18, 24)",
        ["LabelTickAlignment"] = "Выравнивание засечек по вертикали:",
        ["TickAlignCenter"] = "По центру",
        ["TickAlignBottom"] = "Снизу",
        ["TickAlignTop"] = "Сверху",
        ["LabelTickColor"] = "Цвет засечек:",
        ["LabelTickOpacity"] = "Прозрачность засечек:",
        ["LabelTickBaseHeight"] = "Базовая высота засечки (4–24 px):",
        ["CheckShowHourLabels"] = "Показывать цифры часов в Hover",
        ["LabelHourLabelStep"] = "Шаг подписей часов:",
        ["Step1h"] = "Каждый час (00, 01...)",
        ["Step3h"] = "Каждые 3 часа (00:00, 03:00...)",
        ["Step6h"] = "Каждые 6 часов (00:00, 06:00, 12:00, 18:00)",

        ["HeaderCursorHover"] = "Курсор времени, Hover и карточки",
        ["CheckShowTimeMarker"] = "Показывать вертикальную линию текущего времени",
        ["CheckAdaptiveTimeMarkerColor"] = "Адаптивный цвет курсора (автоконтраст)",
        ["LabelTimeMarkerColor"] = "Цвет линии времени:",
        ["LabelTimeMarkerWidth"] = "Толщина линии времени (1–5 px):",
        ["LabelTimeMarkerHoverInset"] = "Вертикальный отступ в Hover (0–5 px):",
        ["LabelHoverHeight"] = "Высота раскрытия Hover (32–120 px):",
        ["LabelHoverDelay"] = "Задержка перед раскрытием (0–600 ms):",
        ["LabelLeaveDelay"] = "Задержка перед сворачиванием (0–1000 ms):",
        ["LabelMinEventWidth"] = "Мин. ширина сегмента (1–20 px):",
        ["CheckAvoidCuttingCardText"] = "Не перекрывать текст карточек линией времени",
        ["CheckEnableInspectorTooltip"] = "Всплывающий инспектор при наведении на карточку",

        ["HeaderSubscriptions"] = "Подписки на ICS / webcal календари",
        ["ColCalShow"] = "Вкл",
        ["ColCalName"] = "Название",
        ["ColCalUrl"] = "Ссылка ICS / webcal",
        ["TipToggleCalendar"] = "Включить/выключить календарь",
        ["TipCalendarName"] = "Название календаря",
        ["TipCalendarUrl"] = "ICS или webcal:// ссылка",
        ["TipNewCalName"] = "Название (напр. Работа)",
        ["TipNewCalUrl"] = "https://... или webcal://...",
        ["BtnTest"] = "Тест",
        ["BtnDelete"] = "Удалить",
        ["BtnAdd"] = "+ Добавить",
        ["BtnSyncNow"] = "Синхронизировать сейчас",
        ["DefaultCalendarName"] = "Календарь",
        ["MsgEnterCalendarUrl"] = "Введите ссылку на календарь (.ics или webcal://).",
        ["LabelLanguage"] = "Язык интерфейса:",
        ["LanguageAutoOption"] = "Авто из Windows (Auto)",
        ["LabelTimeZone"] = "Часовой пояс:",
        ["TimeZoneLocalOption"] = "Локальный (системный часовой пояс)",
        ["LabelSyncInterval"] = "Интервал синхронизации (мин, 1–1440):",
        ["CheckAutostart"] = "Запускать вместе с Windows",
        ["LabelFullscreen"] = "Поведение в Fullscreen:",
        ["FsSendToBottomThenHide"] = "На задний план, иначе скрывать",
        ["FsAlwaysHide"] = "Всегда скрывать",
        ["FsIgnore"] = "Игнорировать",

        ["BtnResetDefaults"] = "Сбросить по умолчанию",
        ["BtnOpenConfigFolder"] = "Открыть config.json",
        ["CheckPreviewHover"] = "Закрепить Hover",
        ["BtnCancel"] = "Отмена",
        ["BtnSave"] = "Сохранить",
        ["StatusReady"] = "Готов",
        ["StatusChecking"] = "Проверка...",
        ["StatusSynced"] = "Синхронизирован",
        ["StatusSaved"] = "Сохранено",
        ["StatusErrorFmt"] = "Ошибка: {0}",
        ["StatusSyncing"] = "Статус: синхронизация...",
        ["StatusLastSyncFmt"] = "Последняя синхронизация: {0} ({1})",

        ["SyncWaiting"] = "Ожидание синхронизации",
        ["SyncNoActiveCalendars"] = "Нет активных календарей",
        ["SyncCacheLoaded"] = "Кэш загружен",
        ["SyncOkFmt"] = "OK ({0}/{1})",
        ["SyncPartialFmt"] = "Частично: {0} OK, {1} ошибок",
        ["TestInvalidUrl"] = "Некорректный URL (ожидается https:// или webcal://)",
        ["TestNoVCalendar"] = "Ответ не является iCal (.ics) календарём (возможно, это HTML-ссылка — используйте Экспорт → iCal)",
        ["TestSuccessFmt"] = "Успешно: событий на сегодня — {0}",
        ["TestErrorFmt"] = "Ошибка: {0}",
        ["UntitledEvent"] = "(Без названия)",
        ["StatePast"] = "Прошедшее",
        ["StateActive"] = "Активное / Пре-триггер",
        ["StateUpcoming"] = "Предстоящее",
        ["InspectorOverlaps"] = "Пересекается с другим событием"
    };

    public static string NormalizeLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return AutoLanguage;
        }

        string trimmed = code.Trim();
        if (string.Equals(trimmed, AutoLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return AutoLanguage;
        }

        if (string.Equals(trimmed, RussianLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return RussianLanguage;
        }

        return DefaultLanguage;
    }

    public static string ResolveEffectiveLanguage(string? setting, CultureInfo? uiCultureOverride = null)
    {
        string normalized = NormalizeLanguage(setting);
        if (string.Equals(normalized, RussianLanguage, StringComparison.Ordinal))
        {
            return RussianLanguage;
        }

        if (string.Equals(normalized, DefaultLanguage, StringComparison.Ordinal))
        {
            return DefaultLanguage;
        }

        CultureInfo culture = uiCultureOverride ?? CultureInfo.CurrentUICulture;
        return string.Equals(culture.TwoLetterISOLanguageName, RussianLanguage, StringComparison.OrdinalIgnoreCase)
            ? RussianLanguage
            : DefaultLanguage;
    }

    public static void SetLanguage(string? code)
    {
        string normalized = NormalizeLanguage(code);
        string effective = ResolveEffectiveLanguage(normalized);
        _currentSetting = normalized;
        if (string.Equals(_currentLanguage, effective, StringComparison.Ordinal))
        {
            return;
        }

        _currentLanguage = effective;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        IReadOnlyDictionary<string, string> dict = _currentLanguage == RussianLanguage ? Russian : English;
        if (dict.TryGetValue(key, out string? value))
        {
            return value;
        }

        return English.TryGetValue(key, out string? fallback) ? fallback : key;
    }

    public static string Format(string key, params object[] args)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), args);
    }

    public static IReadOnlyCollection<string> GetAllKeys(string language)
    {
        return NormalizeLanguage(language) == RussianLanguage ? Russian.Keys.ToArray() : English.Keys.ToArray();
    }
}
