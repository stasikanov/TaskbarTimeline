using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskbarTimeline.Interop;
using TaskbarTimeline.Models;
using TaskbarTimeline.Services;

namespace TaskbarTimeline.UI;

/// <summary>
/// Borderless transparent AppBar window hosting the 24-hour timeline bar and hover card view.
/// </summary>
public partial class TimelineWindow : Window
{
    private readonly IcsCalendarService _calendarService;
    private readonly AppBarController _appBarController;
    private readonly FullscreenMonitorService _fullscreenMonitor;
    private readonly MaximizedWindowMonitorService _maximizedMonitor;
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _hoverDelayTimer;
    private readonly DispatcherTimer _leaveDelayTimer;

    private AppConfig _config;
    private List<TimelineEvent> _todayEvents = new();
    private DateTime _currentCivilDate;
    private DateTimeOffset _lastTickUtc = DateTimeOffset.UtcNow;
    private double _nowFraction;
    private bool _isExpanded;
    private bool _isPreviewHoverPinned;
    private bool _isClosing;

    public FullscreenMonitorService FullscreenMonitor => _fullscreenMonitor;
    public bool IsPrimaryMonitor => _appBarController.IsPrimaryMonitor;
    public string? TargetDeviceName => _appBarController.TargetDeviceName;

    public TimelineWindow(AppConfig initialConfig, IcsCalendarService calendarService, bool isPrimaryMonitor = true, string? targetDeviceName = null)
    {
        InitializeComponent();

        _config = initialConfig.Clone();
        _config.Normalize();
        _calendarService = calendarService;

        _appBarController = new AppBarController(this, isPrimaryMonitor, targetDeviceName);
        _fullscreenMonitor = new FullscreenMonitorService(this, _appBarController);
        _maximizedMonitor = new MaximizedWindowMonitorService(this, _appBarController);
        _maximizedMonitor.MaximizedStateChanged += (_, hasMax) => RenderView.SetHasMaximizedWindowOnMonitor(hasMax);

        _tickTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _tickTimer.Tick += OnTick;

        _hoverDelayTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _hoverDelayTimer.Tick += OnHoverDelayElapsed;

        _leaveDelayTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _leaveDelayTimer.Tick += OnLeaveDelayElapsed;

        _calendarService.CalendarsUpdated += OnCalendarsUpdated;
        _appBarController.DisplayOrThemeChanged += OnDisplayOrThemeChanged;

        RenderView.MouseEnter += OnRenderViewMouseEnter;
        RenderView.MouseLeave += OnRenderViewMouseLeave;
        RenderView.HoveredCardChanged += OnHoveredCardChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnSystemDisplayOrTimeChanged;
        SystemEvents.TimeChanged += OnSystemDisplayOrTimeChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _appBarController.AttachAndRegister();
        UpdateAppBarGeometry();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyConfig(_config);
        _fullscreenMonitor.Start();
        _maximizedMonitor.Start();
        RenderView.SetHasMaximizedWindowOnMonitor(_maximizedMonitor.HasMaximizedWindow);
        _tickTimer.Start();
    }

    /// <summary>
    /// Applies a new configuration immediately, updating AppBar geometry, events, and rendering.
    /// </summary>
    public void ApplyConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config.Clone();
        _config.Normalize();

        _fullscreenMonitor.SetBehavior(_config.FullscreenBehavior);
        _hoverDelayTimer.Interval = TimeSpan.FromMilliseconds(_config.HoverDelayMs);
        _leaveDelayTimer.Interval = TimeSpan.FromMilliseconds(_config.LeaveDelayMs);

        UpdateAppBarGeometry();
        if (_isExpanded)
        {
            _appBarController.SetHoverGeometry(_config.HoverHeight, _config.TaskbarOffsetY, isExpanded: true);
        }
        RenderView.InvalidateTaskbarThemeCache();
        _maximizedMonitor.EvaluateNow();
        RenderView.SetHasMaximizedWindowOnMonitor(_maximizedMonitor.HasMaximizedWindow);
        RefreshEventsAndNow(forceReloadEvents: true);
        RenderView.UpdateAppearance(_config);
    }

    public void UnregisterAppBarSafely()
    {
        _appBarController.Unregister();
    }

    public void SetPreviewHoverPinned(bool pinned)
    {
        if (_isClosing || _isPreviewHoverPinned == pinned)
        {
            return;
        }

        _isPreviewHoverPinned = pinned;
        if (pinned)
        {
            _leaveDelayTimer.Stop();
            _hoverDelayTimer.Stop();
            ExpandTimeline();
        }
        else if (!RenderView.IsMouseOver)
        {
            CollapseTimeline();
        }
    }

    private void UpdateAppBarGeometry()
    {
        double idleVisualHeight = ComputeIdleVisualHeightDip(_config);
        _appBarController.UpdateAppBarPosition(_config.IdleTrackHeight, _config.TaskbarOffsetY, idleVisualHeight);
    }

    private static double ComputeIdleVisualHeightDip(AppConfig cfg)
    {
        double maxH = cfg.IdleTrackHeight;
        if (cfg.ActiveVisible && cfg.ActiveShapeAccent && cfg.IdleTrackHeight <= 3)
        {
            maxH = Math.Max(maxH, cfg.IdleTrackHeight + 2.0);
        }

        if (cfg.ShowTimeMarker)
        {
            maxH = Math.Max(maxH, Math.Max(cfg.IdleTrackHeight + 2.0, 6.0));
        }

        return maxH;
    }

    private void OnCalendarsUpdated(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => RefreshEventsAndNow(forceReloadEvents: true));
    }

    private void OnDisplayOrThemeChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateAppBarGeometry();
            _maximizedMonitor.EvaluateNow();
            RenderView.InvalidateTaskbarThemeCache();
            RenderView.InvalidateVisual();
        });
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateAppBarGeometry();
                RefreshEventsAndNow(forceReloadEvents: true);
                if (IsPrimaryMonitor)
                {
                    _ = _calendarService.SyncNowAsync(_config);
                }
            });
        }
    }

    private void OnSystemDisplayOrTimeChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateAppBarGeometry();
            _maximizedMonitor.EvaluateNow();
            RefreshEventsAndNow(forceReloadEvents: true);
        });
    }

    private void OnTick(object? sender, EventArgs e)
    {
        DateTimeOffset utcNow = DateTimeOffset.UtcNow;
        bool timeJump = Math.Abs((utcNow - _lastTickUtc).TotalSeconds) > 5.0;
        _lastTickUtc = utcNow;

        RefreshEventsAndNow(forceReloadEvents: timeJump);
    }

    private void RefreshEventsAndNow(bool forceReloadEvents)
    {
        TimeZoneInfo tz = _config.ResolveTimeZone();
        DateTimeOffset nowInTz = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);

        if (forceReloadEvents || nowInTz.Date != _currentCivilDate)
        {
            bool rolledOverMidnight = _currentCivilDate != default && nowInTz.Date != _currentCivilDate;
            _currentCivilDate = nowInTz.Date;
            _todayEvents = _calendarService.GetEventsForDate(_currentCivilDate, _config);
            if (rolledOverMidnight && IsPrimaryMonitor)
            {
                _ = _calendarService.SyncNowAsync(_config);
            }
        }

        foreach (TimelineEvent ev in _todayEvents)
        {
            ev.UpdateState(nowInTz, _config.PreStartTriggerSec);
        }

        DateTime dayStartLocal = DateTime.SpecifyKind(_currentCivilDate, DateTimeKind.Unspecified);
        DateTime dayEndLocal = dayStartLocal.AddDays(1);
        DateTimeOffset dayStart = new(dayStartLocal, tz.GetUtcOffset(dayStartLocal));
        DateTimeOffset dayEnd = new(dayEndLocal, tz.GetUtcOffset(dayEndLocal));
        double totalSec = (dayEnd - dayStart).TotalSeconds;
        if (totalSec <= 0) totalSec = 86400.0;

        _nowFraction = Math.Clamp((nowInTz - dayStart).TotalSeconds / totalSec, 0.0, 1.0);
        RenderView.UpdateTimelineData(_todayEvents, _currentCivilDate, tz, _nowFraction, _config);
    }

    private void OnRenderViewMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _leaveDelayTimer.Stop();
        if (_isExpanded)
        {
            return;
        }

        if (_config.HoverDelayMs <= 0)
        {
            ExpandTimeline();
        }
        else
        {
            _hoverDelayTimer.Interval = TimeSpan.FromMilliseconds(_config.HoverDelayMs);
            _hoverDelayTimer.Start();
        }
    }

    private void OnRenderViewMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hoverDelayTimer.Stop();
        CardTooltipPopup.IsOpen = false;

        if (!_isExpanded || _isPreviewHoverPinned)
        {
            return;
        }

        if (_config.LeaveDelayMs <= 0)
        {
            CollapseTimeline();
        }
        else
        {
            _leaveDelayTimer.Interval = TimeSpan.FromMilliseconds(_config.LeaveDelayMs);
            _leaveDelayTimer.Start();
        }
    }

    private void OnHoverDelayElapsed(object? sender, EventArgs e)
    {
        _hoverDelayTimer.Stop();
        if (RenderView.IsMouseOver)
        {
            ExpandTimeline();
        }
    }

    private void OnLeaveDelayElapsed(object? sender, EventArgs e)
    {
        _leaveDelayTimer.Stop();
        if (!_isPreviewHoverPinned && !RenderView.IsMouseOver)
        {
            CollapseTimeline();
        }
    }

    private void ExpandTimeline()
    {
        if (_isExpanded || _isClosing)
        {
            return;
        }

        _isExpanded = true;
        _appBarController.SetHoverGeometry(_config.HoverHeight, _config.TaskbarOffsetY, isExpanded: true);
        AnimateExpandProgress(target: 1.0, onCompleted: null);
    }

    private void CollapseTimeline()
    {
        if (!_isExpanded || _isClosing)
        {
            return;
        }

        _isExpanded = false;
        CardTooltipPopup.IsOpen = false;
        AnimateExpandProgress(target: 0.0, onCompleted: () =>
        {
            if (!_isExpanded && !_isClosing)
            {
                _appBarController.SetHoverGeometry(_config.HoverHeight, _config.TaskbarOffsetY, isExpanded: false);
            }
        });
    }

    private void AnimateExpandProgress(double target, Action? onCompleted)
    {
        var anim = new DoubleAnimation
        {
            To = target,
            Duration = TimeSpan.FromMilliseconds(140),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };

        if (onCompleted is not null)
        {
            anim.Completed += (_, _) => onCompleted();
        }

        RenderView.BeginAnimation(TimelineRenderView.ExpandProgressProperty, anim);
    }

    private void OnHoveredCardChanged(object? sender, HoveredCardInfo? info)
    {
        if (info is null || !_isExpanded || !_config.EnableInspectorTooltip)
        {
            CardTooltipPopup.IsOpen = false;
            return;
        }

        System.Windows.Media.Color accentColor = ParseHexColorHelper(info.AccentHex);
        var accentBrush = new SolidColorBrush(accentColor);
        accentBrush.Freeze();
        TooltipAccentDot.Fill = accentBrush;

        TooltipTimeText.Text = info.TimeRange;
        TooltipStatusText.Text = info.State switch
        {
            EventState.Active => LocalizationService.Get("StateActive"),
            EventState.Past => LocalizationService.Get("StatePast"),
            _ => LocalizationService.Get("StateUpcoming")
        };

        var badgeBg = new SolidColorBrush(System.Windows.Media.Color.FromArgb(44, accentColor.R, accentColor.G, accentColor.B));
        badgeBg.Freeze();
        TooltipStatusBadge.Background = badgeBg;
        TooltipStatusText.Foreground = accentBrush;

        TooltipTitleText.Text = info.Title;

        bool hasCalendar = !string.IsNullOrWhiteSpace(info.CalendarName);
        TooltipCalendarText.Text = info.CalendarName;
        TooltipCalendarText.Visibility = hasCalendar ? Visibility.Visible : Visibility.Collapsed;

        TooltipOverlapText.Text = info.HasOverlap ? LocalizationService.Get("InspectorOverlaps") : string.Empty;
        TooltipOverlapText.Visibility = info.HasOverlap ? Visibility.Visible : Visibility.Collapsed;
        TooltipOverlapText.Margin = hasCalendar ? new Thickness(8, 0, 0, 0) : new Thickness(0);

        TooltipMetaPanel.Visibility = (hasCalendar || info.HasOverlap) ? Visibility.Visible : Visibility.Collapsed;

        TooltipBorder.Measure(new System.Windows.Size(360, double.PositiveInfinity));
        double popupW = Math.Max(120.0, TooltipBorder.DesiredSize.Width);
        double popupH = Math.Max(34.0, TooltipBorder.DesiredSize.Height);

        double centerX = info.CardRect.Left + info.CardRect.Width / 2.0;
        double maxLeft = Math.Max(6.0, RenderView.ActualWidth - popupW - 6.0);
        double popupX = Math.Clamp(centerX - popupW / 2.0, 6.0, maxLeft);
        double popupY = info.BarTopY - popupH - 6.0;

        CardTooltipPopup.PlacementTarget = RenderView;
        CardTooltipPopup.HorizontalOffset = popupX;
        CardTooltipPopup.VerticalOffset = popupY;
        CardTooltipPopup.IsOpen = true;
    }

    private static System.Windows.Media.Color ParseHexColorHelper(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            string s = hex.Trim().TrimStart('#');
            if (s.Length == 6 &&
                byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
                byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
                byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                return System.Windows.Media.Color.FromRgb(r, g, b);
            }
        }
        return System.Windows.Media.Color.FromRgb(0xFF, 0xC1, 0x07);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _isPreviewHoverPinned = false;
        _tickTimer.Stop();
        _hoverDelayTimer.Stop();
        _leaveDelayTimer.Stop();

        _calendarService.CalendarsUpdated -= OnCalendarsUpdated;
        _appBarController.DisplayOrThemeChanged -= OnDisplayOrThemeChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnSystemDisplayOrTimeChanged;
        SystemEvents.TimeChanged -= OnSystemDisplayOrTimeChanged;

        _fullscreenMonitor.Dispose();
        _maximizedMonitor.Dispose();
        _appBarController.Dispose();
    }
}

public sealed record HoveredCardInfo(
    string TimeRange,
    string Title,
    string CalendarName,
    bool HasOverlap,
    System.Windows.Rect CardRect,
    EventState State,
    string AccentHex,
    double BarTopY);

/// <summary>
/// Custom DPI-crisp DrawingContext renderer and hit-tester implementing the prototype Idle &amp; Hover visuals.
/// </summary>
public sealed class TimelineRenderView : FrameworkElement
{
    public static readonly DependencyProperty ExpandProgressProperty = DependencyProperty.Register(
        nameof(ExpandProgress),
        typeof(double),
        typeof(TimelineRenderView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private AppConfig _config = AppConfig.CreateDefault();
    private IReadOnlyList<TimelineEvent> _events = Array.Empty<TimelineEvent>();
    private DateTime _civilDate = DateTime.Today;
    private TimeZoneInfo _tz = TimeZoneInfo.Local;
    private double _nowFraction;

    private readonly List<(HoverLayoutEngine.LayoutItem Item, System.Windows.Rect Rect, string AccentHex, double BarTopY)> _cardHitRects = new();
    private HoveredCardInfo? _lastHoveredCard;
    private TimelineEvent? _hoveredEvent;

    private bool? _cachedLightTaskbar;
    private System.Windows.Media.Color? _cachedTaskbarColor;
    private bool _hasMaximizedWindowOnMonitor;

    public event EventHandler<HoveredCardInfo?>? HoveredCardChanged;

    public double ExpandProgress
    {
        get => (double)GetValue(ExpandProgressProperty);
        set => SetValue(ExpandProgressProperty, value);
    }

    public TimelineRenderView()
    {
        MouseMove += OnMouseMoveInternal;
        MouseLeave += OnMouseLeaveInternal;
    }

    public void UpdateAppearance(AppConfig config)
    {
        _config = config;
        InvalidateVisual();
    }

    public void UpdateTimelineData(
        IReadOnlyList<TimelineEvent> events,
        DateTime civilDate,
        TimeZoneInfo tz,
        double nowFraction,
        AppConfig config)
    {
        _events = events;
        _civilDate = civilDate;
        _tz = tz;
        _nowFraction = nowFraction;
        _config = config;
        InvalidateVisual();
    }

    public void InvalidateTaskbarThemeCache()
    {
        _cachedLightTaskbar = null;
        _cachedTaskbarColor = null;
    }

    public void SetHasMaximizedWindowOnMonitor(bool hasMaximized)
    {
        if (_hasMaximizedWindowOnMonitor == hasMaximized)
        {
            return;
        }

        _hasMaximizedWindowOnMonitor = hasMaximized;
        InvalidateVisual();
    }

    private void OnMouseMoveInternal(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (ExpandProgress < 0.85 || _cardHitRects.Count == 0)
        {
            SetHoveredCard(null, null);
            return;
        }

        System.Windows.Point pos = e.GetPosition(this);
        foreach (var entry in _cardHitRects)
        {
            if (entry.Rect.Contains(pos))
            {
                string timeRange = entry.Item.Event.TimeRangeLabel(_tz);
                string cleanTitle = CollapseWhitespace(entry.Item.Event.Title);
                SetHoveredCard(
                    new HoveredCardInfo(
                        timeRange,
                        cleanTitle,
                        entry.Item.Event.CalendarName,
                        entry.Item.HasOverlap,
                        entry.Rect,
                        entry.Item.Event.State,
                        entry.AccentHex,
                        entry.BarTopY),
                    entry.Item.Event);
                return;
            }
        }

        SetHoveredCard(null, null);
    }

    private void OnMouseLeaveInternal(object sender, System.Windows.Input.MouseEventArgs e)
    {
        SetHoveredCard(null, null);
    }

    private void SetHoveredCard(HoveredCardInfo? info, TimelineEvent? hoveredEvent)
    {
        bool eventChanged = !ReferenceEquals(_hoveredEvent, hoveredEvent);
        _hoveredEvent = hoveredEvent;
        Cursor = info is not null ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;

        if (eventChanged)
        {
            InvalidateVisual();
        }

        if (Equals(_lastHoveredCard, info))
        {
            return;
        }

        _lastHoveredCard = info;
        HoveredCardChanged?.Invoke(this, info);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _cardHitRects.Clear();

        double width = ActualWidth;
        double totalHeight = ActualHeight;
        if (width <= 1 || totalHeight <= 1)
        {
            return;
        }

        double progress = Math.Clamp(ExpandProgress, 0.0, 1.0);
        double baselineY = Math.Max(0.0, totalHeight - _config.TaskbarOffsetY);
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double snappedBottom = Math.Floor(baselineY * dpi.DpiScaleY) / dpi.DpiScaleY;

        if (progress <= 0.02)
        {
            RenderIdle(dc, width, snappedBottom);
        }
        else
        {
            RenderExpanded(dc, width, snappedBottom, progress, dpi);
        }
    }

    private void RenderIdle(DrawingContext dc, double width, double baselineY)
    {
        // Invisible 1/255 alpha hit-test strip strictly within IdleTrackHeight above TaskbarOffsetY
        double hitTop = Math.Max(0.0, baselineY - _config.IdleTrackHeight);
        var hitBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
        hitBrush.Freeze();
        dc.DrawRectangle(hitBrush, null, new System.Windows.Rect(0, hitTop, width, baselineY - hitTop));

        if (_config.ShowTrackInIdle)
        {
            bool shouldDrawOpaqueTrack = _config.AlwaysOpaqueIdleTrack || _hasMaximizedWindowOnMonitor;
            if (shouldDrawOpaqueTrack)
            {
                System.Windows.Media.Color trackBase = ResolveTrackColor(out _);
                var trackBrush = CreateFrozenBrush(trackBase, 1.0);
                dc.DrawRectangle(trackBrush, null, new System.Windows.Rect(0, baselineY - _config.IdleTrackHeight, width, _config.IdleTrackHeight));
            }
        }

        if (_config.IdleOverlapPriority == IdleOverlapPriority.PastUpcomingActive)
        {
            DrawIdleEventsByState(dc, width, baselineY, EventState.Active);
            DrawIdleEventsByState(dc, width, baselineY, EventState.Upcoming);
            DrawIdleEventsByState(dc, width, baselineY, EventState.Past);
        }
        else
        {
            DrawIdleEventsByState(dc, width, baselineY, EventState.Past);
            DrawIdleEventsByState(dc, width, baselineY, EventState.Upcoming);
            DrawIdleEventsByState(dc, width, baselineY, EventState.Active);
        }

        if (_config.ShowTimeMarker)
        {
            double markerW = _config.TimeMarkerWidth;
            double markerH = Math.Max(_config.IdleTrackHeight + 2.0, 6.0);
            double markerX = Math.Clamp(_nowFraction * width - markerW / 2.0, 0.0, Math.Max(0.0, width - markerW));
            var markerBrush = CreateFrozenBrush(_config.TimeMarkerColor, 1.0);

            if (_config.EnableGlow)
            {
                var glowBrush = CreateFrozenBrush(_config.TimeMarkerColor, 0.25);
                dc.DrawRoundedRectangle(glowBrush, null, new System.Windows.Rect(markerX - 2, baselineY - markerH - 1, markerW + 4, markerH + 1), 2, 2);
            }

            dc.DrawRectangle(markerBrush, null, new System.Windows.Rect(markerX, baselineY - markerH, markerW, markerH));
        }
    }

    private void DrawIdleEventsByState(DrawingContext dc, double width, double baselineY, EventState targetState)
    {
        (bool isVisible, string defaultHex, double opacity) = targetState switch
        {
            EventState.Past => (_config.PastVisible, _config.PastColor, _config.PastOpacity),
            EventState.Active => (_config.ActiveVisible, _config.ActiveColor, _config.ActiveOpacity),
            _ => (_config.UpcomingVisible, _config.UpcomingColor, _config.UpcomingOpacity)
        };

        if (!isVisible)
        {
            return;
        }

        double trackH = _config.IdleTrackHeight;
        double trackTop = Math.Max(0.0, baselineY - trackH);

        double segY;
        double segH;
        double cornerRadius = 0.0;

        if (trackH <= 3)
        {
            if (targetState == EventState.Active && _config.ActiveShapeAccent)
            {
                segH = trackH + 1.5;
                segY = Math.Max(0.0, baselineY - segH);
                cornerRadius = 1.5;
            }
            else
            {
                segH = trackH;
                segY = trackTop;
            }
        }
        else if (_config.ProportionalIdleInset)
        {
            double baseInset = trackH >= 9 ? 1.5 : 1.0;
            double insetY = (targetState == EventState.Active && _config.ActiveShapeAccent)
                ? Math.Max(0.0, baseInset - 0.5)
                : baseInset;
            segH = Math.Max(1.5, trackH - insetY * 2.0);
            segY = trackTop + insetY;
            cornerRadius = Math.Min(segH / 2.0, 2.5);
        }
        else
        {
            segH = trackH;
            segY = trackTop;
        }

        foreach (TimelineEvent ev in _events)
        {
            if (ev.State != targetState)
            {
                continue;
            }

            (double startFrac, double endFrac) = ev.GetDayFractionRange(_civilDate, _tz);
            if (endFrac <= startFrac && startFrac is <= 0.0 or >= 1.0)
            {
                continue;
            }

            double rawX = startFrac * width;
            double rawW = (endFrac - startFrac) * width;
            double w = Math.Max(_config.MinEventWidthPx, rawW);
            double x = Math.Min(rawX, Math.Max(0.0, width - w));

            string colorHex = targetState == EventState.Upcoming && !string.IsNullOrWhiteSpace(ev.CustomUpcomingColorHex)
                ? ev.CustomUpcomingColorHex!
                : defaultHex;

            var brush = CreateFrozenBrush(colorHex, opacity);
            var rect = new System.Windows.Rect(x, segY, w, segH);

            if (_config.EnableGlow && targetState == EventState.Active)
            {
                var glowBrush = CreateFrozenBrush(colorHex, 0.28 * opacity);
                dc.DrawRoundedRectangle(glowBrush, null, new System.Windows.Rect(x - 1.5, segY - 1.5, w + 3.0, segH + 3.0), 2.5, 2.5);
            }

            if (cornerRadius > 0.0)
            {
                dc.DrawRoundedRectangle(brush, null, rect, cornerRadius, cornerRadius);
            }
            else
            {
                dc.DrawRectangle(brush, null, rect);
            }
        }
    }

    private void RenderExpanded(DrawingContext dc, double width, double baselineY, double progress, DpiScale dpi)
    {
        double currentHeight = _config.IdleTrackHeight + (_config.HoverHeight - _config.IdleTrackHeight) * progress;
        double barTop = Math.Floor(Math.Max(0.0, baselineY - currentHeight) * dpi.DpiScaleY) / dpi.DpiScaleY;
        var barRect = new System.Windows.Rect(0, barTop, width, Math.Max(1.0, baselineY - barTop));

        // 1. Borderless backdrop (no outer borders/hairlines)
        System.Windows.Media.Color baseCol = ResolveTrackColor(out bool isLightTheme);
        byte bgAlpha = (byte)Math.Clamp(Math.Round(255.0 * _config.HoverBackgroundOpacity * progress), 1, 255);
        var bgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(bgAlpha, baseCol.R, baseCol.G, baseCol.B));
        bgBrush.Freeze();
        dc.DrawRectangle(bgBrush, null, barRect);

        dc.PushClip(new RectangleGeometry(barRect));
        try
        {
            // 2. Optional track line in Hover (off by default)
            if (_config.ShowTrackInHover)
            {
                double trackH = Math.Min(barRect.Height, Math.Max(1.0, _config.IdleTrackHeight));
                var trackBrush = CreateFrozenBrush(baseCol, _config.TrackOpacity * progress);
                dc.DrawRectangle(trackBrush, null, new System.Windows.Rect(0, baselineY - trackH, width, trackH));
            }

            // 3. Hourly ticks (0..24) & optional labels
            DrawHourlyTicks(dc, width, barTop, baselineY, progress, isLightTheme, dpi);

            // 4. Compute Hover cards (full height for single events, 2-3 lanes inside overlap clusters)
            List<(HoverLayoutEngine.LayoutItem Item, System.Windows.Rect CardRect)> computedCards =
                progress > 0.35
                    ? ComputeHoverCardRects(width, barTop, baselineY)
                    : new List<(HoverLayoutEngine.LayoutItem, System.Windows.Rect)>();

            // 5. Current time marker (drawn under cards and optionally interrupted around card text)
            if (_config.ShowTimeMarker)
            {
                DrawHoverCurrentTimeMarker(dc, width, barTop, baselineY, progress, computedCards);
            }

            // 6. Two-line event cards on top
            if (computedCards.Count > 0)
            {
                DrawHoverCards(dc, computedCards, barTop, progress, isLightTheme, dpi.PixelsPerDip);
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    private void DrawHoverCurrentTimeMarker(
        DrawingContext dc,
        double width,
        double barTop,
        double baselineY,
        double progress,
        List<(HoverLayoutEngine.LayoutItem Item, System.Windows.Rect CardRect)> computedCards)
    {
        double markerW = _config.TimeMarkerWidth;
        double markerX = Math.Clamp(_nowFraction * width - markerW / 2.0, 0.0, Math.Max(0.0, width - markerW));
        double markerRight = markerX + markerW;
        double opacity = 0.85 * progress;
        var lineBrush = CreateFrozenBrush(_config.TimeMarkerColor, opacity);

        List<(double Top, double Bottom)> segments;
        if (_config.AvoidCuttingCardText && computedCards.Count > 0)
        {
            var blocked = new List<(double Top, double Bottom)>();
            foreach ((_, System.Windows.Rect rect) in computedCards)
            {
                if (rect.Right + 1.0 >= markerX && rect.Left - 1.0 <= markerRight)
                {
                    blocked.Add((rect.Top - 1.5, rect.Bottom + 1.5));
                }
            }
            segments = HoverLayoutEngine.SubtractVerticalIntervals(barTop, baselineY, blocked);
        }
        else
        {
            segments = new List<(double Top, double Bottom)> { (barTop, baselineY) };
        }

        if (_config.EnableGlow)
        {
            var glowBrush = CreateFrozenBrush(_config.TimeMarkerColor, 0.22 * progress);
            foreach ((double segTop, double segBot) in segments)
            {
                dc.DrawRectangle(glowBrush, null, new System.Windows.Rect(markerX - 2, segTop, markerW + 4, segBot - segTop));
            }
        }

        foreach ((double segTop, double segBot) in segments)
        {
            dc.DrawRectangle(lineBrush, null, new System.Windows.Rect(markerX, segTop, markerW, segBot - segTop));
        }
    }

    private void DrawHourlyTicks(DrawingContext dc, double width, double barTop, double baselineY, double progress, bool isLightTheme, DpiScale dpi)
    {
        if (!_config.ShowHourlyTicks)
        {
            return;
        }

        double barHeight = Math.Max(1.0, baselineY - barTop);
        double tickW = Math.Max(1.0 / dpi.DpiScaleX, 1.0);
        double baseOpacity = _config.TickOpacity * progress;

        var minorBrush = CreateFrozenBrush(_config.TickColor, baseOpacity);
        var majorBrush = CreateFrozenBrush(_config.TickColor, Math.Min(1.0, baseOpacity * 1.55));

        System.Windows.Media.Brush? labelBrush = null;
        if (_config.ShowHourLabels)
        {
            System.Windows.Media.Color textCol = isLightTheme
                ? System.Windows.Media.Color.FromArgb((byte)Math.Round(160 * progress), 25, 25, 25)
                : System.Windows.Media.Color.FromArgb((byte)Math.Round(160 * progress), 226, 232, 240);
            labelBrush = new SolidColorBrush(textCol);
            labelBrush.Freeze();
        }

        var labelTypeface = new Typeface(new System.Windows.Media.FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        for (int hour = 0; hour <= 24; hour++)
        {
            bool isMajor = _config.Hierarchical6hTicks && (hour % 6 == 0);
            double rawX = (hour / 24.0) * width;
            double x = hour == 24
                ? Math.Max(0.0, width - tickW)
                : Math.Clamp(Math.Round(rawX * dpi.DpiScaleX) / dpi.DpiScaleX, 0.0, Math.Max(0.0, width - tickW));

            double desiredH = isMajor ? Math.Round(_config.TickBaseHeight * 1.75) : _config.TickBaseHeight;
            double thisTickH = Math.Min(barHeight, Math.Max(1.0, desiredH));

            double rawTop = _config.TickAlignment switch
            {
                TickAlignment.Bottom => baselineY - thisTickH,
                TickAlignment.Top => barTop,
                _ => barTop + (barHeight - thisTickH) / 2.0
            };

            double snappedTop = Math.Floor(rawTop * dpi.DpiScaleY) / dpi.DpiScaleY;
            double snappedHeight = _config.TickAlignment == TickAlignment.Bottom
                ? Math.Max(1.0, baselineY - snappedTop)
                : Math.Min(barHeight, Math.Round(thisTickH * dpi.DpiScaleY) / dpi.DpiScaleY);

            dc.DrawRectangle(
                isMajor ? majorBrush : minorBrush,
                null,
                new System.Windows.Rect(x, snappedTop, tickW, Math.Max(1.0, snappedHeight)));

            if (labelBrush is not null && hour < 24 && (hour % _config.HourLabelStep == 0))
            {
                string labelText = _config.HourLabelStep == 1
                    ? hour.ToString("00", CultureInfo.InvariantCulture)
                    : string.Create(CultureInfo.InvariantCulture, $"{hour:00}:00");

                var ft = new FormattedText(
                    labelText,
                    CultureInfo.InvariantCulture,
                    System.Windows.FlowDirection.LeftToRight,
                    labelTypeface,
                    9.0,
                    labelBrush,
                    dpi.PixelsPerDip);

                double labelY = _config.TickAlignment == TickAlignment.Top
                    ? Math.Max(barTop + 2.0, baselineY - ft.Height - 2.0)
                    : barTop + 2.0;

                dc.DrawText(ft, new System.Windows.Point(x + tickW + 2.0, labelY));
            }
        }
    }

    private List<(HoverLayoutEngine.LayoutItem Item, System.Windows.Rect CardRect)> ComputeHoverCardRects(double width, double barTop, double baselineY)
    {
        var visibleEvents = _events.Where(ev => ev.State switch
        {
            EventState.Past => _config.PastVisible,
            EventState.Active => _config.ActiveVisible,
            _ => _config.UpcomingVisible
        }).ToList();

        List<HoverLayoutEngine.LayoutItem> layout = HoverLayoutEngine.AssignOverlapLanes(
            visibleEvents,
            _civilDate,
            _tz,
            width,
            _config.MinEventWidthPx,
            _config.StackOverlapsInHover);

        var cards = new List<(HoverLayoutEngine.LayoutItem, System.Windows.Rect)>(layout.Count);
        if (layout.Count == 0)
        {
            return cards;
        }

        bool labelsAtTop = _config.ShowHourlyTicks && _config.ShowHourLabels && _config.TickAlignment != TickAlignment.Top;
        bool labelsAtBottom = _config.ShowHourlyTicks && _config.ShowHourLabels && _config.TickAlignment == TickAlignment.Top;

        double topPad = labelsAtTop ? 14.0 : 5.0;
        double bottomPad = labelsAtBottom ? 14.0 : 5.0;
        double bandTop = barTop + topPad;
        double availHeight = Math.Max(14.0, (baselineY - bottomPad) - bandTop);

        foreach (HoverLayoutEngine.LayoutItem item in layout)
        {
            int lanes = Math.Max(1, item.RowCount);
            double rowGap = lanes >= 3 ? 2.0 : 3.0;
            double totalGap = rowGap * (lanes - 1);
            double cardHeight = Math.Max(10.0, (availHeight - totalGap) / lanes);
            double cardTop = bandTop + item.Row * (cardHeight + rowGap);

            cards.Add((item, new System.Windows.Rect(item.X, cardTop, item.Width, cardHeight)));
        }

        return cards;
    }

    private void DrawHoverCards(
        DrawingContext dc,
        List<(HoverLayoutEngine.LayoutItem Item, System.Windows.Rect CardRect)> cards,
        double barTop,
        double progress,
        bool isLightTheme,
        double pixelsPerDip)
    {
        var timeTypeface = new Typeface(new System.Windows.Media.FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var activeTimeTypeface = new Typeface(new System.Windows.Media.FontFamily("Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var titleTypeface = new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        double contentAlphaScale = Math.Clamp((progress - 0.35) / 0.65, 0.0, 1.0);
        double dpi = pixelsPerDip;

        foreach ((HoverLayoutEngine.LayoutItem item, System.Windows.Rect cardRect) in cards)
        {
            double cardHeight = cardRect.Height;
            bool isHovered = ReferenceEquals(_hoveredEvent, item.Event);

            (System.Windows.Media.Brush fillBrush, System.Windows.Media.Pen borderPen, System.Windows.Media.Brush textBrush, System.Windows.Media.Brush subTextBrush, string accentHex) =
                ResolveCardVisuals(item.Event, contentAlphaScale, isLightTheme, isHovered);

            if (_config.EnableGlow && item.Event.State == EventState.Active)
            {
                var glowBrush = CreateFrozenBrush(accentHex, (isHovered ? 0.30 : 0.20) * contentAlphaScale);
                var glowRect = new System.Windows.Rect(cardRect.X - 1.5, cardRect.Y - 1.5, cardRect.Width + 3.0, cardRect.Height + 3.0);
                dc.DrawRoundedRectangle(glowBrush, null, glowRect, 6.0, 6.0);
            }

            dc.DrawRoundedRectangle(fillBrush, borderPen, cardRect, 5.0, 5.0);

            if (item.Event.State == EventState.Active && cardRect.Width >= 8.0 && cardRect.Height >= 10.0)
            {
                var stripBrush = CreateFrozenBrush(accentHex, Math.Clamp(0.95 * contentAlphaScale, 0.2, 1.0));
                var stripRect = new System.Windows.Rect(cardRect.X + 2.0, cardRect.Y + 3.0, 2.5, Math.Max(4.0, cardRect.Height - 6.0));
                dc.DrawRoundedRectangle(stripBrush, null, stripRect, 1.25, 1.25);
            }

            double leftInset = item.Event.State == EventState.Active ? 7.0 : 5.0;
            double rightInset = 5.0;
            double usableWidth = Math.Max(0.0, cardRect.Width - leftInset - rightInset);

            if (usableWidth >= 16.0)
            {
                string timeRange = item.Event.TimeRangeLabel(_tz);
                string titleStr = CollapseWhitespace(item.Event.Title);

                dc.PushClip(new RectangleGeometry(new System.Windows.Rect(cardRect.X + leftInset - 1, cardRect.Y + 1, usableWidth + 2, Math.Max(0, cardRect.Height - 2))));
                try
                {
                    Typeface tfTime = item.Event.State == EventState.Active ? activeTimeTypeface : timeTypeface;
                    if (cardHeight >= 25.0)
                    {
                        double timeSize = cardHeight >= 30.0 ? 9.5 : 8.5;
                        double titleSize = cardHeight >= 30.0 ? 10.5 : 9.5;
                        var timeFt = CreateEllipsisText(timeRange, tfTime, timeSize, subTextBrush, usableWidth, dpi);
                        var titleFt = CreateEllipsisText(titleStr, titleTypeface, titleSize, textBrush, usableWidth, dpi);

                        double lineGap = cardHeight >= 30.0 ? 0.5 : -0.5;
                        double blockH = timeFt.Height + titleFt.Height + lineGap;
                        if (blockH <= cardHeight - 1.0)
                        {
                            double startY = cardRect.Y + (cardHeight - blockH) / 2.0;
                            dc.DrawText(timeFt, new System.Windows.Point(cardRect.X + leftInset, startY));
                            dc.DrawText(titleFt, new System.Windows.Point(cardRect.X + leftInset, startY + timeFt.Height + lineGap));
                        }
                        else
                        {
                            // Fallback for tight height: draw crisp title centered without slicing
                            double textY = cardRect.Y + Math.Max(0.0, (cardHeight - titleFt.Height) / 2.0);
                            dc.DrawText(titleFt, new System.Windows.Point(cardRect.X + leftInset, textY));
                        }
                    }
                    else
                    {
                        // 3-lane overlap or compact height: single crisp line that fits vertically
                        double compactSize = cardHeight >= 18.0 ? 9.5 : 8.5;
                        var compactFt = CreateEllipsisText(titleStr, titleTypeface, compactSize, textBrush, usableWidth, dpi);
                        double textY = cardRect.Y + Math.Max(0.0, (cardHeight - compactFt.Height) / 2.0);
                        dc.DrawText(compactFt, new System.Windows.Point(cardRect.X + leftInset, textY));
                    }
                }
                finally
                {
                    dc.Pop();
                }
            }

            _cardHitRects.Add((item, cardRect, accentHex, barTop));
        }
    }

    private static FormattedText CreateEllipsisText(
        string text,
        Typeface typeface,
        double fontSize,
        System.Windows.Media.Brush brush,
        double maxWidth,
        double pixelsPerDip) => new(
        text,
        CultureInfo.InvariantCulture,
        System.Windows.FlowDirection.LeftToRight,
        typeface,
        fontSize,
        brush,
        pixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };

    private (System.Windows.Media.Brush Fill, System.Windows.Media.Pen Border, System.Windows.Media.Brush Text, System.Windows.Media.Brush SubText, string AccentHex) ResolveCardVisuals(
        TimelineEvent ev,
        double alphaScale,
        bool isLightTheme,
        bool isHovered)
    {
        (string defaultHex, double styleOpacity) = ev.State switch
        {
            EventState.Past => (_config.PastColor, _config.PastOpacity),
            EventState.Active => (_config.ActiveColor, _config.ActiveOpacity),
            _ => (_config.UpcomingColor, _config.UpcomingOpacity)
        };

        string hex = ev.State == EventState.Upcoming && !string.IsNullOrWhiteSpace(ev.CustomUpcomingColorHex)
            ? ev.CustomUpcomingColorHex!
            : defaultHex;

        System.Windows.Media.Color baseColor = ParseHexColor(hex);
        double effectiveAlpha = alphaScale * styleOpacity;
        double hoverBoost = isHovered ? 0.14 : 0.0;

        double fillOpacity = ev.State switch
        {
            EventState.Past => Math.Clamp(0.24 * effectiveAlpha + hoverBoost, 0.04, 0.45),
            EventState.Active => Math.Clamp(0.24 * effectiveAlpha + hoverBoost, 0.06, 0.56),
            _ => Math.Clamp(0.20 * effectiveAlpha + hoverBoost, 0.05, 0.48)
        };

        var fillBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
            (byte)Math.Round(255 * fillOpacity),
            baseColor.R,
            baseColor.G,
            baseColor.B));
        fillBrush.Freeze();

        double borderAlpha = ev.State == EventState.Active
            ? Math.Clamp((isHovered ? 255 : 225) * effectiveAlpha, 0, 255)
            : Math.Clamp((isHovered ? 205 : 120) * effectiveAlpha, 0, 255);
        var borderColor = System.Windows.Media.Color.FromArgb(
            (byte)Math.Round(borderAlpha),
            baseColor.R,
            baseColor.G,
            baseColor.B);
        var borderPen = new System.Windows.Media.Pen(new SolidColorBrush(borderColor), (ev.State == EventState.Active || isHovered) ? 1.5 : 1.0);
        borderPen.Freeze();

        byte textAlpha = ev.State == EventState.Past
            ? (byte)Math.Clamp(Math.Round((isHovered ? 215 : 155) * alphaScale * Math.Max(0.45, styleOpacity)), 0, 255)
            : (byte)Math.Clamp(Math.Round(245 * Math.Max(0.35, effectiveAlpha)), 0, 255);
        byte subAlpha = (byte)Math.Clamp(Math.Round(textAlpha * 0.82), 0, 255);

        System.Windows.Media.Color textColor = isLightTheme
            ? System.Windows.Media.Color.FromArgb(textAlpha, 22, 24, 29)
            : System.Windows.Media.Color.FromArgb(textAlpha, 248, 250, 252);
        System.Windows.Media.Color subColor = isLightTheme
            ? System.Windows.Media.Color.FromArgb(subAlpha, 45, 50, 60)
            : System.Windows.Media.Color.FromArgb(subAlpha, 215, 222, 232);

        var textBrush = new SolidColorBrush(textColor);
        var subTextBrush = new SolidColorBrush(subColor);
        textBrush.Freeze();
        subTextBrush.Freeze();

        return (fillBrush, borderPen, textBrush, subTextBrush, hex);
    }

    private System.Windows.Media.Color ResolveTrackColor(out bool isLightTheme)
    {
        if (_config.MatchTaskbarColor)
        {
            isLightTheme = IsSystemLightTheme();
            return GetTaskbarBaseColor(isLightTheme);
        }

        System.Windows.Media.Color custom = ParseHexColor(_config.TaskbarColor);
        isLightTheme = (0.299 * custom.R + 0.587 * custom.G + 0.114 * custom.B) > 140;
        return custom;
    }

    private bool IsSystemLightTheme()
    {
        if (_cachedLightTaskbar.HasValue)
        {
            return _cachedLightTaskbar.Value;
        }

        try
        {
            using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            object? val = personalize?.GetValue("SystemUsesLightTheme") ?? personalize?.GetValue("AppsUseLightTheme");
            bool light = val is int i && i == 1;
            _cachedLightTaskbar = light;
            return light;
        }
        catch
        {
            _cachedLightTaskbar = false;
            return false;
        }
    }

    private System.Windows.Media.Color GetTaskbarBaseColor(bool lightTaskbar)
    {
        if (_cachedTaskbarColor.HasValue)
        {
            return _cachedTaskbarColor.Value;
        }

        try
        {
            using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            if (personalize?.GetValue("ColorPrevalence") is int prev && prev == 1)
            {
                using RegistryKey? dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false);
                if (dwm?.GetValue("AccentColor") is int abgr)
                {
                    byte r = (byte)(abgr & 0xFF);
                    byte g = (byte)((abgr >> 8) & 0xFF);
                    byte b = (byte)((abgr >> 16) & 0xFF);
                    var col = System.Windows.Media.Color.FromRgb(r, g, b);
                    _cachedTaskbarColor = col;
                    return col;
                }
            }
        }
        catch
        {
        }

        System.Windows.Media.Color fallback = lightTaskbar
            ? System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3)
            : ParseHexColor(_config.TaskbarColor);
        _cachedTaskbarColor = fallback;
        return fallback;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex, double opacity)
    {
        return CreateFrozenBrush(ParseHexColor(hex), opacity);
    }

    private static SolidColorBrush CreateFrozenBrush(System.Windows.Media.Color c, double opacity)
    {
        byte a = (byte)Math.Clamp(Math.Round(c.A * opacity), 0, 255);
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    private static System.Windows.Media.Color ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return System.Windows.Media.Colors.White;
        }

        string s = hex.Trim();
        if (s.StartsWith('#'))
        {
            s = s[1..];
        }

        if (s.Length == 6 &&
            byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return System.Windows.Media.Color.FromRgb(r, g, b);
        }

        if (s.Length == 8 &&
            byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a) &&
            byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r8) &&
            byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g8) &&
            byte.TryParse(s[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b8))
        {
            return System.Windows.Media.Color.FromArgb(a, r8, g8, b8);
        }

        return System.Windows.Media.Colors.White;
    }

    private static string CollapseWhitespace(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        return input.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }
}
