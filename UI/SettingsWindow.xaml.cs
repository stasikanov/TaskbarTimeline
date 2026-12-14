using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskbarTimeline.Interop;
using TaskbarTimeline.Models;
using TaskbarTimeline.Services;

namespace TaskbarTimeline.UI;

public partial class SettingsWindow : Window
{
    private readonly ConfigService _configService;
    private readonly IcsCalendarService _calendarService;
    private AppConfig _originalConfig;
    private AppConfig _workingConfig;
    private string _originalSnapshotJson = string.Empty;
    private readonly DispatcherTimer _saveFeedbackTimer;
    private bool _suppressUiEvents = true;

    private readonly ObservableCollection<CalendarRowVm> _calendarRows = new();

    public event EventHandler<AppConfig>? PreviewConfigChanged;
    public event EventHandler<AppConfig>? ConfigSaved;
    public event EventHandler<bool>? PreviewHoverToggled;

    public SettingsWindow(AppConfig currentConfig, ConfigService configService, IcsCalendarService calendarService)
    {
        _configService = configService;
        _calendarService = calendarService;
        _originalConfig = currentConfig.Clone();
        _originalConfig.Normalize();
        _workingConfig = currentConfig.Clone();
        _workingConfig.Normalize();

        LocalizationService.SetLanguage(_workingConfig.Language);

        InitializeComponent();
        TryLoadWindowIcon();
        SystemThemeHelper.ApplyThemeResources(Resources);

        _saveFeedbackTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _saveFeedbackTimer.Tick += (_, _) =>
        {
            _saveFeedbackTimer.Stop();
            SaveFeedbackText.Text = string.Empty;
        };

        CalendarsItemsControl.ItemsSource = _calendarRows;

        PopulateDynamicCombos();
        LoadFromConfig(_workingConfig);
        ApplyLocalization();
        _originalSnapshotJson = SerializeConfigSnapshot(_workingConfig);
        UpdateSaveCancelVisibility();
        UpdateSyncStatusLabel();

        SourceInitialized += OnSourceInitialized;
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        Closed += OnWindowClosed;
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Color or UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
        {
            Dispatcher.BeginInvoke(() =>
            {
                SystemThemeHelper.ApplyThemeResources(Resources);
                ApplyDwmWindowTheme();
            });
        }
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            if (UriParser.IsKnownScheme("pack"))
            {
                Icon = BitmapFrame.Create(new Uri("pack://application:,,,/TaskbarTimeline;component/Resources/app.ico"));
            }
        }
        catch
        {
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyDwmWindowTheme();
    }

    private void ApplyDwmWindowTheme()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        bool isLight = SystemThemeHelper.IsAppsLightTheme();
        int darkMode = isLight ? 0 : 1;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

        int backdrop = NativeMethods.DWMSBT_MAINWINDOW;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

        int cornerPref = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
    }

    private void OnNavTabChecked(object sender, RoutedEventArgs e)
    {
        if (PageCalendars is null)
        {
            return;
        }

        PageCalendars.Visibility = NavCalendars.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageIdleMode.Visibility = NavIdleMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageHoverMode.Visibility = NavHoverMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageEventsCursor.Visibility = NavEventsCursor.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageGeneralSystem.Visibility = NavGeneralSystem.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        UpdateActivePageHeader();
        ContentScrollViewer.ScrollToTop();
    }

    private void UpdateActivePageHeader()
    {
        if (NavCalendars.IsChecked == true)
            ActivePageTitleText.Text = LocalizationService.Get("TabCalendars");
        else if (NavIdleMode.IsChecked == true)
            ActivePageTitleText.Text = LocalizationService.Get("TabIdleMode");
        else if (NavHoverMode.IsChecked == true)
            ActivePageTitleText.Text = LocalizationService.Get("TabHoverMode");
        else if (NavEventsCursor.IsChecked == true)
            ActivePageTitleText.Text = LocalizationService.Get("TabEventsCursor");
        else
            ActivePageTitleText.Text = LocalizationService.Get("TabGeneralSystem");
    }

    private void PopulateDynamicCombos()
    {
        bool prevSuppress = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            MonitorDisplayMode selectedDisplayMode = _workingConfig.DisplayMode;
            IdleOverlapPriority selectedPriority = _workingConfig.IdleOverlapPriority;
            TickAlignment selectedTickAlign = _workingConfig.TickAlignment;
            int selectedStep = _workingConfig.HourLabelStep;
            string selectedLanguage = LocalizationService.NormalizeLanguage(_workingConfig.Language);
            string selectedTz = _workingConfig.TimeZoneId;
            FullscreenBehavior selectedFs = _workingConfig.FullscreenBehavior;

            LanguageCombo.ItemsSource = new[]
            {
                new ComboOption<string>(LocalizationService.AutoLanguage, LocalizationService.Get("LanguageAutoOption")),
                new ComboOption<string>(LocalizationService.RussianLanguage, "Русский"),
                new ComboOption<string>(LocalizationService.DefaultLanguage, "English")
            };
            LanguageCombo.DisplayMemberPath = nameof(ComboOption<string>.Label);
            LanguageCombo.SelectedValuePath = nameof(ComboOption<string>.Value);
            LanguageCombo.SelectedValue = selectedLanguage;

            DisplayModeCombo.ItemsSource = new[]
            {
                new ComboOption<MonitorDisplayMode>(MonitorDisplayMode.PrimaryOnly, LocalizationService.Get("MonitorPrimaryOnly")),
                new ComboOption<MonitorDisplayMode>(MonitorDisplayMode.AllMonitors, LocalizationService.Get("MonitorAllMonitors"))
            };
            DisplayModeCombo.DisplayMemberPath = nameof(ComboOption<MonitorDisplayMode>.Label);
            DisplayModeCombo.SelectedValuePath = nameof(ComboOption<MonitorDisplayMode>.Value);
            DisplayModeCombo.SelectedValue = selectedDisplayMode;

            IdlePriorityCombo.ItemsSource = new[]
            {
                new ComboOption<IdleOverlapPriority>(IdleOverlapPriority.ActiveUpcomingPast, LocalizationService.Get("PriorityActiveFirst")),
                new ComboOption<IdleOverlapPriority>(IdleOverlapPriority.PastUpcomingActive, LocalizationService.Get("PriorityPastFirst"))
            };
            IdlePriorityCombo.DisplayMemberPath = nameof(ComboOption<IdleOverlapPriority>.Label);
            IdlePriorityCombo.SelectedValuePath = nameof(ComboOption<IdleOverlapPriority>.Value);
            IdlePriorityCombo.SelectedValue = selectedPriority;

            TickAlignmentCombo.ItemsSource = new[]
            {
                new ComboOption<TickAlignment>(TickAlignment.Center, LocalizationService.Get("TickAlignCenter")),
                new ComboOption<TickAlignment>(TickAlignment.Bottom, LocalizationService.Get("TickAlignBottom")),
                new ComboOption<TickAlignment>(TickAlignment.Top, LocalizationService.Get("TickAlignTop"))
            };
            TickAlignmentCombo.DisplayMemberPath = nameof(ComboOption<TickAlignment>.Label);
            TickAlignmentCombo.SelectedValuePath = nameof(ComboOption<TickAlignment>.Value);
            TickAlignmentCombo.SelectedValue = selectedTickAlign;

            HourLabelStepCombo.ItemsSource = new[]
            {
                new ComboOption<int>(1, LocalizationService.Get("Step1h")),
                new ComboOption<int>(3, LocalizationService.Get("Step3h")),
                new ComboOption<int>(6, LocalizationService.Get("Step6h"))
            };
            HourLabelStepCombo.DisplayMemberPath = nameof(ComboOption<int>.Label);
            HourLabelStepCombo.SelectedValuePath = nameof(ComboOption<int>.Value);
            HourLabelStepCombo.SelectedValue = selectedStep;

            var tzOptions = new List<ComboOption<string>>
            {
                new("Local", LocalizationService.Get("TimeZoneLocalOption"))
            };
            foreach (TimeZoneInfo tz in TimeZoneInfo.GetSystemTimeZones())
            {
                tzOptions.Add(new ComboOption<string>(tz.Id, tz.DisplayName));
            }
            TimeZoneCombo.ItemsSource = tzOptions;
            TimeZoneCombo.SelectedValue = selectedTz;
            if (TimeZoneCombo.SelectedItem is null)
            {
                TimeZoneCombo.SelectedValue = "Local";
            }

            FullscreenCombo.ItemsSource = new[]
            {
                new ComboOption<FullscreenBehavior>(FullscreenBehavior.SendToBottomThenHide, LocalizationService.Get("FsSendToBottomThenHide")),
                new ComboOption<FullscreenBehavior>(FullscreenBehavior.AlwaysHide, LocalizationService.Get("FsAlwaysHide")),
                new ComboOption<FullscreenBehavior>(FullscreenBehavior.Ignore, LocalizationService.Get("FsIgnore"))
            };
            FullscreenCombo.DisplayMemberPath = nameof(ComboOption<FullscreenBehavior>.Label);
            FullscreenCombo.SelectedValuePath = nameof(ComboOption<FullscreenBehavior>.Value);
            FullscreenCombo.SelectedValue = selectedFs;
        }
        finally
        {
            _suppressUiEvents = prevSuppress;
        }
    }

    private void LoadFromConfig(AppConfig cfg)
    {
        _suppressUiEvents = true;
        try
        {
            DisplayModeCombo.SelectedValue = cfg.DisplayMode;
            MatchTaskbarColorCheck.IsChecked = cfg.MatchTaskbarColor;
            TaskbarColorBox.Text = cfg.TaskbarColor;
            UpdateBrushPreview(TaskbarColorSwatch, cfg.TaskbarColor);
            TrackOpacitySlider.Value = Math.Round(cfg.TrackOpacity * 100.0);
            MatchHoverColorToTaskbarCheck.IsChecked = cfg.MatchHoverColorToTaskbar;
            HoverBgColorBox.Text = cfg.HoverBackgroundColor;
            UpdateBrushPreview(HoverBgColorSwatch, cfg.HoverBackgroundColor);
            HoverBgOpacitySlider.Value = Math.Round(cfg.HoverBackgroundOpacity * 100.0);
            IdleTrackHeightSlider.Value = cfg.IdleTrackHeight;
            TaskbarOffsetYSlider.Value = cfg.TaskbarOffsetY;
            ShowTrackInIdleCheck.IsChecked = cfg.ShowTrackInIdle;
            AlwaysOpaqueIdleTrackCheck.IsChecked = cfg.AlwaysOpaqueIdleTrack;
            EnableGlowCheck.IsChecked = cfg.EnableGlow;

            PastVisibleCheck.IsChecked = cfg.PastVisible;
            PastColorBox.Text = cfg.PastColor;
            UpdateBrushPreview(PastColorSwatch, cfg.PastColor);
            PastOpacitySlider.Value = Math.Round(cfg.PastOpacity * 100.0);

            UpcomingVisibleCheck.IsChecked = cfg.UpcomingVisible;
            UpcomingColorBox.Text = cfg.UpcomingColor;
            UpdateBrushPreview(UpcomingColorSwatch, cfg.UpcomingColor);
            UpcomingOpacitySlider.Value = Math.Round(cfg.UpcomingOpacity * 100.0);

            ActiveVisibleCheck.IsChecked = cfg.ActiveVisible;
            ActiveColorBox.Text = cfg.ActiveColor;
            UpdateBrushPreview(ActiveColorSwatch, cfg.ActiveColor);
            ActiveOpacitySlider.Value = Math.Round(cfg.ActiveOpacity * 100.0);

            PreStartSlider.Value = cfg.PreStartTriggerSec;
            ActiveShapeAccentCheck.IsChecked = cfg.ActiveShapeAccent;
            ProportionalIdleInsetCheck.IsChecked = cfg.ProportionalIdleInset;
            StackOverlapsInHoverCheck.IsChecked = cfg.StackOverlapsInHover;
            IdlePriorityCombo.SelectedValue = cfg.IdleOverlapPriority;

            ShowHourlyTicksCheck.IsChecked = cfg.ShowHourlyTicks;
            Hierarchical6hTicksCheck.IsChecked = cfg.Hierarchical6hTicks;
            TickAlignmentCombo.SelectedValue = cfg.TickAlignment;
            TickColorBox.Text = cfg.TickColor;
            UpdateBrushPreview(TickColorSwatch, cfg.TickColor);
            TickOpacitySlider.Value = Math.Round(cfg.TickOpacity * 100.0);
            TickBaseHeightSlider.Value = cfg.TickBaseHeight;
            ShowHourLabelsCheck.IsChecked = cfg.ShowHourLabels;
            HourLabelStepCombo.SelectedValue = cfg.HourLabelStep;

            ShowTimeMarkerCheck.IsChecked = cfg.ShowTimeMarker;
            AdaptiveTimeMarkerColorCheck.IsChecked = cfg.AdaptiveTimeMarkerColor;
            TimeMarkerColorBox.Text = cfg.TimeMarkerColor;
            UpdateBrushPreview(TimeMarkerColorSwatch, cfg.TimeMarkerColor);
            TimeMarkerWidthSlider.Value = cfg.TimeMarkerWidth;
            TimeMarkerHoverInsetSlider.Value = cfg.TimeMarkerHoverInset;
            HoverHeightSlider.Value = cfg.HoverHeight;
            HoverDelaySlider.Value = cfg.HoverDelayMs;
            LeaveDelaySlider.Value = cfg.LeaveDelayMs;
            MinWidthSlider.Value = cfg.MinEventWidthPx;
            AvoidCuttingCardTextCheck.IsChecked = cfg.AvoidCuttingCardText;
            EnableInspectorTooltipCheck.IsChecked = cfg.EnableInspectorTooltip;

            _calendarRows.Clear();
            foreach (CalendarSourceConfig cal in cfg.Calendars)
            {
                _calendarRows.Add(new CalendarRowVm(cal.Clone(), _calendarService.GetCalendarStatusError(cal.Id), OnAnyRowChanged));
            }

            LanguageCombo.SelectedValue = LocalizationService.NormalizeLanguage(cfg.Language);
            TimeZoneCombo.SelectedValue = string.IsNullOrWhiteSpace(cfg.TimeZoneId) ? "Local" : cfg.TimeZoneId;
            if (TimeZoneCombo.SelectedItem is null)
            {
                TimeZoneCombo.SelectedValue = "Local";
            }
            SyncIntervalBox.Text = cfg.SyncIntervalMinutes.ToString(CultureInfo.InvariantCulture);
            FullscreenCombo.SelectedValue = cfg.FullscreenBehavior;
            AutostartCheck.IsChecked = cfg.AutostartEnabled;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        UpdateControlDependencies();
    }

    private void ApplyLocalization()
    {
        Title = LocalizationService.Get("SettingsTitle");

        NavCalendars.Content = LocalizationService.Get("TabCalendars");
        NavIdleMode.Content = LocalizationService.Get("TabIdleMode");
        NavHoverMode.Content = LocalizationService.Get("TabHoverMode");
        NavEventsCursor.Content = LocalizationService.Get("TabEventsCursor");
        NavGeneralSystem.Content = LocalizationService.Get("TabGeneralSystem");
        UpdateActivePageHeader();

        TitleSyncNowCard.Text = LocalizationService.Get("TitleSyncNowCard");
        PageSyncNowButton.Content = LocalizationService.Get("BtnSyncNow");

        TitleDisplayMode.Text = LocalizationService.Get("LabelDisplayMode").TrimEnd(':');
        DescDisplayMode.Text = LocalizationService.Get("DescDisplayMode");
        TitleMatchTaskbarColor.Text = LocalizationService.Get("CheckMatchTaskbarColor");
        DescMatchTaskbarColor.Text = LocalizationService.Get("DescMatchTaskbarColor");
        TitleTaskbarColor.Text = LocalizationService.Get("LabelTaskbarColor").TrimEnd(':');
        DescTaskbarColor.Text = LocalizationService.Get("DescTaskbarColor");
        TitleTrackOpacity.Text = LocalizationService.Get("LabelTrackOpacity").TrimEnd(':');
        DescTrackOpacity.Text = LocalizationService.Get("DescTrackOpacity");
        TitleMatchHoverColorToTaskbar.Text = LocalizationService.Get("CheckMatchHoverColorToTaskbar");
        DescMatchHoverColorToTaskbar.Text = LocalizationService.Get("DescMatchHoverColorToTaskbar");
        TitleHoverBgColor.Text = LocalizationService.Get("LabelHoverBgColor").TrimEnd(':');
        DescHoverBgColor.Text = LocalizationService.Get("DescHoverBgColor");
        TitleHoverBgOpacity.Text = LocalizationService.Get("LabelHoverBgOpacity").TrimEnd(':');
        DescHoverBgOpacity.Text = LocalizationService.Get("DescHoverBgOpacity");
        TitleIdleTrackHeight.Text = LocalizationService.Get("LabelIdleTrackHeight").TrimEnd(':');
        DescIdleTrackHeight.Text = LocalizationService.Get("DescIdleTrackHeight");
        TitleTaskbarOffsetY.Text = LocalizationService.Get("LabelTaskbarOffsetY").TrimEnd(':');
        DescTaskbarOffsetY.Text = LocalizationService.Get("DescTaskbarOffsetY");
        TitleShowTrackInIdle.Text = LocalizationService.Get("CheckShowTrackInIdle");
        DescShowTrackInIdle.Text = LocalizationService.Get("DescShowTrackInIdle");
        TitleAlwaysOpaqueIdleTrack.Text = LocalizationService.Get("CheckAlwaysOpaqueIdleTrack");
        DescAlwaysOpaqueIdleTrack.Text = LocalizationService.Get("DescAlwaysOpaqueIdleTrack");
        TitleEnableGlow.Text = LocalizationService.Get("CheckEnableGlow");
        DescEnableGlow.Text = LocalizationService.Get("DescEnableGlow");

        CardPastTitleText.Text = LocalizationService.Get("CardPastTitle");
        DescPastEventsText.Text = LocalizationService.Get("DescPastEvents");
        CardUpcomingTitleText.Text = LocalizationService.Get("CardUpcomingTitle");
        DescUpcomingEventsText.Text = LocalizationService.Get("DescUpcomingEvents");
        CardActiveTitleText.Text = LocalizationService.Get("CardActiveTitle");
        DescActiveEventsText.Text = LocalizationService.Get("DescActiveEvents");

        LabelPastColorText.Text = LocalizationService.Get("LabelColor").TrimEnd(':');
        LabelUpcomingColorText.Text = LocalizationService.Get("LabelColor").TrimEnd(':');
        LabelActiveColorText.Text = LocalizationService.Get("LabelColor").TrimEnd(':');
        LabelPastOpacityText.Text = LocalizationService.Get("LabelOpacity").TrimEnd(':');
        LabelUpcomingOpacityText.Text = LocalizationService.Get("LabelOpacity").TrimEnd(':');
        LabelActiveOpacityText.Text = LocalizationService.Get("LabelOpacity").TrimEnd(':');
        LabelPreStartSecText.Text = LocalizationService.Get("LabelPreStartSec").TrimEnd(':');
        DescPreStartSecText.Text = LocalizationService.Get("DescPreStartSec");

        TitleActiveShapeAccent.Text = LocalizationService.Get("CheckActiveShapeAccent");
        DescActiveShapeAccent.Text = LocalizationService.Get("DescActiveShapeAccent");
        TitleProportionalIdleInset.Text = LocalizationService.Get("CheckProportionalIdleInset");
        DescProportionalIdleInset.Text = LocalizationService.Get("DescProportionalIdleInset");
        TitleStackOverlapsInHover.Text = LocalizationService.Get("CheckStackOverlapsInHover");
        DescStackOverlapsInHover.Text = LocalizationService.Get("DescStackOverlapsInHover");
        TitleIdleOverlapPriority.Text = LocalizationService.Get("LabelIdleOverlapPriority").TrimEnd(':');
        DescIdleOverlapPriority.Text = LocalizationService.Get("DescIdleOverlapPriority");

        TitleShowHourlyTicks.Text = LocalizationService.Get("CheckShowHourlyTicks");
        DescShowHourlyTicks.Text = LocalizationService.Get("DescShowHourlyTicks");
        TitleHierarchical6hTicks.Text = LocalizationService.Get("CheckHierarchical6hTicks");
        DescHierarchical6hTicks.Text = LocalizationService.Get("DescHierarchical6hTicks");
        TitleTickAlignment.Text = LocalizationService.Get("LabelTickAlignment").TrimEnd(':');
        DescTickAlignment.Text = LocalizationService.Get("DescTickAlignment");
        TitleTickColor.Text = LocalizationService.Get("LabelTickColor").TrimEnd(':');
        DescTickColor.Text = LocalizationService.Get("DescTickColor");
        TitleTickOpacity.Text = LocalizationService.Get("LabelTickOpacity").TrimEnd(':');
        DescTickOpacity.Text = LocalizationService.Get("DescTickOpacity");
        TitleTickBaseHeight.Text = LocalizationService.Get("LabelTickBaseHeight").TrimEnd(':');
        DescTickBaseHeight.Text = LocalizationService.Get("DescTickBaseHeight");
        TitleShowHourLabels.Text = LocalizationService.Get("CheckShowHourLabels");
        DescShowHourLabels.Text = LocalizationService.Get("DescShowHourLabels");
        TitleHourLabelStep.Text = LocalizationService.Get("LabelHourLabelStep").TrimEnd(':');
        DescHourLabelStep.Text = LocalizationService.Get("DescHourLabelStep");

        CardTimeMarkerTitleText.Text = LocalizationService.Get("CardTimeMarkerTitle");
        DescShowTimeMarker.Text = LocalizationService.Get("DescShowTimeMarker");
        TitleAdaptiveTimeMarkerColor.Text = LocalizationService.Get("CheckAdaptiveTimeMarkerColor");
        DescAdaptiveTimeMarkerColor.Text = LocalizationService.Get("DescAdaptiveTimeMarkerColor");
        TitleTimeMarkerColor.Text = LocalizationService.Get("LabelTimeMarkerColor").TrimEnd(':');
        DescTimeMarkerColor.Text = LocalizationService.Get("DescTimeMarkerColor");
        TitleTimeMarkerWidth.Text = LocalizationService.Get("LabelTimeMarkerWidth").TrimEnd(':');
        DescTimeMarkerWidth.Text = LocalizationService.Get("DescTimeMarkerWidth");
        TitleTimeMarkerHoverInset.Text = LocalizationService.Get("LabelTimeMarkerHoverInset").TrimEnd(':');
        DescTimeMarkerHoverInset.Text = LocalizationService.Get("DescTimeMarkerHoverInset");
        TitleHoverHeight.Text = LocalizationService.Get("LabelHoverHeight").TrimEnd(':');
        DescHoverHeight.Text = LocalizationService.Get("DescHoverHeight");
        TitleHoverDelay.Text = LocalizationService.Get("LabelHoverDelay").TrimEnd(':');
        DescHoverDelay.Text = LocalizationService.Get("DescHoverDelay");
        TitleLeaveDelay.Text = LocalizationService.Get("LabelLeaveDelay").TrimEnd(':');
        DescLeaveDelay.Text = LocalizationService.Get("DescLeaveDelay");
        TitleMinEventWidth.Text = LocalizationService.Get("LabelMinEventWidth").TrimEnd(':');
        DescMinEventWidth.Text = LocalizationService.Get("DescMinEventWidth");
        TitleAvoidCuttingCardText.Text = LocalizationService.Get("CheckAvoidCuttingCardText");
        DescAvoidCuttingCardText.Text = LocalizationService.Get("DescAvoidCuttingCardText");
        TitleEnableInspectorTooltip.Text = LocalizationService.Get("CheckEnableInspectorTooltip");
        DescEnableInspectorTooltip.Text = LocalizationService.Get("DescEnableInspectorTooltip");

        HeaderSubscriptionsText.Text = LocalizationService.Get("HeaderSubscriptions");
        DescSubscriptionsText.Text = LocalizationService.Get("DescSubscriptions");
        ColCalNameText.Text = LocalizationService.Get("ColCalName");
        ColCalUrlText.Text = LocalizationService.Get("ColCalUrl");
        NewCalNameBox.ToolTip = LocalizationService.Get("TipNewCalName");
        NewCalUrlBox.ToolTip = LocalizationService.Get("TipNewCalUrl");
        AddCalendarBtn.Content = LocalizationService.Get("BtnAdd");

        TitleLanguage.Text = LocalizationService.Get("LabelLanguage").TrimEnd(':');
        DescLanguage.Text = LocalizationService.Get("DescLanguage");
        TitleTimeZone.Text = LocalizationService.Get("LabelTimeZone").TrimEnd(':');
        DescTimeZone.Text = LocalizationService.Get("DescTimeZone");
        TitleSyncInterval.Text = LocalizationService.Get("LabelSyncInterval").TrimEnd(':');
        DescSyncInterval.Text = LocalizationService.Get("DescSyncInterval");
        TitleFullscreen.Text = LocalizationService.Get("LabelFullscreen").TrimEnd(':');
        DescFullscreen.Text = LocalizationService.Get("DescFullscreen");
        TitleAutostart.Text = LocalizationService.Get("CheckAutostart");
        DescAutostart.Text = LocalizationService.Get("DescAutostart");

        PreviewHoverLabelText.Text = LocalizationService.Get("CheckPreviewHover");
        SyncNowBtnText.Text = LocalizationService.Get("BtnSyncNow");
        OpenConfigBtnText.Text = LocalizationService.Get("BtnOpenConfigFolder");
        ResetDefaultsBtnText.Text = LocalizationService.Get("BtnResetDefaults");
        CancelBtn.Content = LocalizationService.Get("BtnCancel");
        SaveBtn.Content = LocalizationService.Get("BtnSave");

        PopulateDynamicCombos();
        UpdateSyncStatusLabel();

        foreach (CalendarRowVm row in _calendarRows)
        {
            row.RefreshLocalization(_calendarService.GetCalendarStatusError(row.Id));
        }
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (LanguageCombo.SelectedValue is string langCode)
        {
            _workingConfig.Language = LocalizationService.NormalizeLanguage(langCode);
            LocalizationService.SetLanguage(_workingConfig.Language);
            ApplyLocalization();
            SyncWorkingConfigFromUi();
            EmitPreview();
        }
    }

    private void OnAnyRowChanged()
    {
        if (_suppressUiEvents) return;
        SyncWorkingConfigFromUi();
        EmitPreview();
    }

    private void OnControlChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        UpdateControlDependencies();
        SyncWorkingConfigFromUi();
        EmitPreview();
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents) return;
        UpdateControlDependencies();
        SyncWorkingConfigFromUi();
        EmitPreview();
    }

    private void OnComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        SyncWorkingConfigFromUi();
        EmitPreview();
    }

    private void OnNumericTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        SyncWorkingConfigFromUi();
        EmitPreview();
    }

    private void OnColorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents || sender is not System.Windows.Controls.TextBox box)
        {
            return;
        }

        if (AppConfig.IsValidHexColor(box.Text))
        {
            Border? swatch = ResolveSwatchForColorBox(box);
            if (swatch is not null)
            {
                UpdateBrushPreview(swatch, box.Text);
            }
            SyncWorkingConfigFromUi();
            EmitPreview();
        }
    }

    private static void SetDependencyState(UIElement? element, bool enabled)
    {
        if (element is null)
        {
            return;
        }

        element.IsEnabled = enabled;
        element.Opacity = enabled ? 1.0 : 0.45;
    }

    private void UpdateControlDependencies()
    {
        if (MatchTaskbarColorCheck is null || ShowTrackInIdleCheck is null || IdleTrackHeightSlider is null)
        {
            return;
        }

        bool showTrackInIdle = ShowTrackInIdleCheck.IsChecked == true;
        bool matchTaskbar = MatchTaskbarColorCheck.IsChecked == true;
        bool matchHoverColor = MatchHoverColorToTaskbarCheck.IsChecked == true;
        int idleHeight = (int)Math.Round(IdleTrackHeightSlider.Value);
        bool proportionalInset = ProportionalIdleInsetCheck.IsChecked == true;

        bool pastVisible = PastVisibleCheck.IsChecked == true;
        bool upcomingVisible = UpcomingVisibleCheck.IsChecked == true;
        bool activeVisible = ActiveVisibleCheck.IsChecked == true;
        int visibleStateCount = (pastVisible ? 1 : 0) + (upcomingVisible ? 1 : 0) + (activeVisible ? 1 : 0);
        bool anyEventVisible = visibleStateCount > 0;

        bool showTicks = ShowHourlyTicksCheck.IsChecked == true;
        bool showHourLabels = ShowHourLabelsCheck.IsChecked == true;
        bool showTimeMarker = ShowTimeMarkerCheck.IsChecked == true;
        bool adaptiveCursor = AdaptiveTimeMarkerColorCheck.IsChecked == true;

        SetDependencyState(CardAlwaysOpaqueIdleTrack, showTrackInIdle);
        SetDependencyState(CardTaskbarColor, !matchTaskbar);
        SetDependencyState(CardTrackOpacity, !matchTaskbar && showTrackInIdle);
        SetDependencyState(CardProportionalIdleInset, idleHeight >= 4);
        SetDependencyState(CardActiveShapeAccent, idleHeight >= 4 && proportionalInset && activeVisible);
        SetDependencyState(CardIdleOverlapPriority, visibleStateCount >= 2);

        SetDependencyState(CardHoverBgColor, !matchHoverColor);
        SetDependencyState(CardHierarchical6hTicks, showTicks);
        SetDependencyState(CardTickAlignment, showTicks);
        SetDependencyState(CardTickColor, showTicks);
        SetDependencyState(CardTickOpacity, showTicks);
        SetDependencyState(CardTickBaseHeight, showTicks);
        SetDependencyState(CardShowHourLabels, showTicks);
        SetDependencyState(CardHourLabelStep, showTicks && showHourLabels);
        SetDependencyState(CardStackOverlapsInHover, anyEventVisible);
        SetDependencyState(CardAvoidCuttingCardText, showTimeMarker && anyEventVisible);
        SetDependencyState(CardEnableInspectorTooltip, anyEventVisible);

        SetDependencyState(PastInnerPanel, pastVisible);
        SetDependencyState(UpcomingInnerPanel, upcomingVisible);
        SetDependencyState(ActiveInnerPanel, activeVisible);
        SetDependencyState(CardMinEventWidth, anyEventVisible);
        SetDependencyState(TimeMarkerInnerPanel, showTimeMarker);
        SetDependencyState(RowTimeMarkerColor, showTimeMarker && !adaptiveCursor);
        SetDependencyState(CardEnableGlow, activeVisible || showTimeMarker);
    }

    private Border? ResolveSwatchForColorBox(System.Windows.Controls.TextBox box)
    {
        if (ReferenceEquals(box, TaskbarColorBox)) return TaskbarColorSwatch;
        if (ReferenceEquals(box, HoverBgColorBox)) return HoverBgColorSwatch;
        if (ReferenceEquals(box, PastColorBox)) return PastColorSwatch;
        if (ReferenceEquals(box, UpcomingColorBox)) return UpcomingColorSwatch;
        if (ReferenceEquals(box, ActiveColorBox)) return ActiveColorSwatch;
        if (ReferenceEquals(box, TickColorBox)) return TickColorSwatch;
        if (ReferenceEquals(box, TimeMarkerColorBox)) return TimeMarkerColorSwatch;
        return null;
    }

    private System.Windows.Controls.TextBox? ResolveColorBoxByName(string? name) => name switch
    {
        nameof(TaskbarColorBox) => TaskbarColorBox,
        nameof(HoverBgColorBox) => HoverBgColorBox,
        nameof(PastColorBox) => PastColorBox,
        nameof(UpcomingColorBox) => UpcomingColorBox,
        nameof(ActiveColorBox) => ActiveColorBox,
        nameof(TickColorBox) => TickColorBox,
        nameof(TimeMarkerColorBox) => TimeMarkerColorBox,
        _ => null
    };

    private void OnPickColorForBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string boxName })
        {
            System.Windows.Controls.TextBox? box = ResolveColorBoxByName(boxName);
            if (box is not null)
            {
                string? picked = PickColorHex(box.Text);
                if (picked is not null)
                {
                    box.Text = picked;
                }
            }
        }
    }

    private void OnPreviewHoverCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        PreviewHoverToggled?.Invoke(this, PreviewHoverCheck.IsChecked == true);
    }

    private void SyncWorkingConfigFromUi()
    {
        if (_suppressUiEvents || _workingConfig is null || TimeZoneCombo is null)
        {
            return;
        }

        if (DisplayModeCombo.SelectedValue is MonitorDisplayMode displayMode)
        {
            _workingConfig.DisplayMode = displayMode;
        }
        _workingConfig.MatchTaskbarColor = MatchTaskbarColorCheck.IsChecked == true;
        if (AppConfig.IsValidHexColor(TaskbarColorBox.Text))
        {
            _workingConfig.TaskbarColor = TaskbarColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.TrackOpacity = TrackOpacitySlider.Value / 100.0;
        _workingConfig.MatchHoverColorToTaskbar = MatchHoverColorToTaskbarCheck.IsChecked == true;
        if (AppConfig.IsValidHexColor(HoverBgColorBox.Text))
        {
            _workingConfig.HoverBackgroundColor = HoverBgColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.HoverBackgroundOpacity = HoverBgOpacitySlider.Value / 100.0;
        _workingConfig.IdleTrackHeight = (int)Math.Round(IdleTrackHeightSlider.Value);
        _workingConfig.TaskbarOffsetY = (int)Math.Round(TaskbarOffsetYSlider.Value);
        _workingConfig.ShowTrackInIdle = ShowTrackInIdleCheck.IsChecked == true;
        _workingConfig.AlwaysOpaqueIdleTrack = AlwaysOpaqueIdleTrackCheck.IsChecked == true;
        _workingConfig.EnableGlow = EnableGlowCheck.IsChecked == true;

        _workingConfig.PastVisible = PastVisibleCheck.IsChecked == true;
        if (AppConfig.IsValidHexColor(PastColorBox.Text))
        {
            _workingConfig.PastColor = PastColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.PastOpacity = PastOpacitySlider.Value / 100.0;

        _workingConfig.UpcomingVisible = UpcomingVisibleCheck.IsChecked == true;
        if (AppConfig.IsValidHexColor(UpcomingColorBox.Text))
        {
            _workingConfig.UpcomingColor = UpcomingColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.UpcomingOpacity = UpcomingOpacitySlider.Value / 100.0;

        _workingConfig.ActiveVisible = ActiveVisibleCheck.IsChecked == true;
        if (AppConfig.IsValidHexColor(ActiveColorBox.Text))
        {
            _workingConfig.ActiveColor = ActiveColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.ActiveOpacity = ActiveOpacitySlider.Value / 100.0;

        _workingConfig.PreStartTriggerSec = (int)Math.Round(PreStartSlider.Value);
        _workingConfig.ActiveShapeAccent = ActiveShapeAccentCheck.IsChecked == true;
        _workingConfig.ProportionalIdleInset = ProportionalIdleInsetCheck.IsChecked == true;
        _workingConfig.StackOverlapsInHover = StackOverlapsInHoverCheck.IsChecked == true;
        if (IdlePriorityCombo.SelectedValue is IdleOverlapPriority priority)
        {
            _workingConfig.IdleOverlapPriority = priority;
        }

        _workingConfig.ShowHourlyTicks = ShowHourlyTicksCheck.IsChecked == true;
        _workingConfig.Hierarchical6hTicks = Hierarchical6hTicksCheck.IsChecked == true;
        if (TickAlignmentCombo.SelectedValue is TickAlignment align)
        {
            _workingConfig.TickAlignment = align;
        }
        if (AppConfig.IsValidHexColor(TickColorBox.Text))
        {
            _workingConfig.TickColor = TickColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.TickOpacity = TickOpacitySlider.Value / 100.0;
        _workingConfig.TickBaseHeight = (int)Math.Round(TickBaseHeightSlider.Value);
        _workingConfig.ShowHourLabels = ShowHourLabelsCheck.IsChecked == true;
        if (HourLabelStepCombo.SelectedValue is int step)
        {
            _workingConfig.HourLabelStep = step;
        }

        _workingConfig.ShowTimeMarker = ShowTimeMarkerCheck.IsChecked == true;
        _workingConfig.AdaptiveTimeMarkerColor = AdaptiveTimeMarkerColorCheck.IsChecked == true;
        if (AppConfig.IsValidHexColor(TimeMarkerColorBox.Text))
        {
            _workingConfig.TimeMarkerColor = TimeMarkerColorBox.Text.Trim().ToUpperInvariant();
        }
        _workingConfig.TimeMarkerWidth = (int)Math.Round(TimeMarkerWidthSlider.Value);
        _workingConfig.TimeMarkerHoverInset = (int)Math.Round(TimeMarkerHoverInsetSlider.Value);
        _workingConfig.HoverHeight = (int)Math.Round(HoverHeightSlider.Value);
        _workingConfig.HoverDelayMs = (int)Math.Round(HoverDelaySlider.Value);
        _workingConfig.LeaveDelayMs = (int)Math.Round(LeaveDelaySlider.Value);
        _workingConfig.MinEventWidthPx = MinWidthSlider.Value;
        _workingConfig.AvoidCuttingCardText = AvoidCuttingCardTextCheck.IsChecked == true;
        _workingConfig.EnableInspectorTooltip = EnableInspectorTooltipCheck.IsChecked == true;

        if (LanguageCombo.SelectedValue is string langCode)
        {
            _workingConfig.Language = LocalizationService.NormalizeLanguage(langCode);
        }
        _workingConfig.Calendars = _calendarRows.Select(r => r.ToModel()).ToList();
        if (TimeZoneCombo.SelectedValue is string tzId && !string.IsNullOrWhiteSpace(tzId))
        {
            _workingConfig.TimeZoneId = tzId;
        }
        if (int.TryParse(SyncIntervalBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int syncMin))
        {
            _workingConfig.SyncIntervalMinutes = syncMin;
        }
        if (FullscreenCombo.SelectedValue is FullscreenBehavior fsBehavior)
        {
            _workingConfig.FullscreenBehavior = fsBehavior;
        }
        _workingConfig.AutostartEnabled = AutostartCheck.IsChecked == true;

        _workingConfig.Normalize();
    }

    private void EmitPreview()
    {
        if (!string.IsNullOrEmpty(SaveFeedbackText.Text))
        {
            _saveFeedbackTimer.Stop();
            SaveFeedbackText.Text = string.Empty;
        }
        UpdateSaveCancelVisibility();
        PreviewConfigChanged?.Invoke(this, _workingConfig.Clone());
    }

    private static string SerializeConfigSnapshot(AppConfig config)
    {
        AppConfig normalized = config.Clone();
        normalized.Normalize();
        return JsonSerializer.Serialize(normalized);
    }

    private void UpdateSaveCancelVisibility()
    {
        bool isDirty = !string.Equals(SerializeConfigSnapshot(_workingConfig), _originalSnapshotJson, StringComparison.Ordinal);
        Visibility vis = isDirty ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.Visibility = vis;
        SaveBtn.Visibility = vis;
    }

    private async void OnAddCalendarClick(object sender, RoutedEventArgs e)
    {
        string rawName = NewCalNameBox.Text?.Trim() ?? string.Empty;
        string rawUrl = NewCalUrlBox.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(rawUrl) &&
            (rawName.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             rawName.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             rawName.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) ||
             rawName.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase)))
        {
            rawUrl = rawName;
            rawName = string.Empty;
        }

        string url = CalendarSourceConfig.NormalizeUrl(rawUrl);
        if (string.IsNullOrWhiteSpace(url))
        {
            System.Windows.MessageBox.Show(this, LocalizationService.Get("MsgEnterCalendarUrl"), "TaskbarTimeline", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string name = string.IsNullOrWhiteSpace(rawName) ? LocalizationService.Get("DefaultCalendarName") : rawName;

        var cal = new CalendarSourceConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Url = url,
            IsEnabled = true
        };
        cal.Normalize();

        var row = new CalendarRowVm(cal, null, OnAnyRowChanged)
        {
            StatusText = LocalizationService.Get("StatusChecking")
        };
        _calendarRows.Add(row);
        NewCalNameBox.Text = string.Empty;
        NewCalUrlBox.Text = string.Empty;

        SyncWorkingConfigFromUi();
        EmitPreview();

        IcsCalendarService.TestCalendarResult result = await _calendarService.SyncSingleCalendarAsync(cal, _workingConfig.ResolveTimeZone());
        row.StatusText = result.Message;
        UpdateSyncStatusLabel();
        EmitPreview();
    }

    private void OnDeleteCalendarClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CalendarRowVm row })
        {
            _calendarRows.Remove(row);
            SyncWorkingConfigFromUi();
            EmitPreview();
        }
    }

    private async void OnTestCalendarClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not CalendarRowVm row)
        {
            return;
        }

        btn.IsEnabled = false;
        row.StatusText = LocalizationService.Get("StatusChecking");
        try
        {
            SyncWorkingConfigFromUi();
            IcsCalendarService.TestCalendarResult result = await _calendarService.SyncSingleCalendarAsync(row.ToModel(), _workingConfig.ResolveTimeZone());
            row.StatusText = result.Message;
            UpdateSyncStatusLabel();
            EmitPreview();
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private async void OnSyncNowClick(object sender, RoutedEventArgs e)
    {
        SyncNowButton.IsEnabled = false;
        PageSyncNowButton.IsEnabled = false;
        string syncingText = LocalizationService.Get("StatusSyncing");
        SyncStatusLabel.Text = syncingText;
        PageSyncStatusLabel.Text = syncingText;
        try
        {
            SyncWorkingConfigFromUi();
            await _calendarService.SyncNowAsync(_workingConfig);
            UpdateSyncStatusLabel();
            foreach (CalendarRowVm row in _calendarRows)
            {
                string? err = _calendarService.GetCalendarStatusError(row.Id);
                row.StatusText = string.IsNullOrEmpty(err)
                    ? LocalizationService.Get("StatusSynced")
                    : LocalizationService.Format("StatusErrorFmt", err);
            }
        }
        finally
        {
            SyncNowButton.IsEnabled = true;
            PageSyncNowButton.IsEnabled = true;
        }
    }

    private void UpdateSyncStatusLabel()
    {
        string timeText = _calendarService.LastSyncUtc.HasValue
            ? _calendarService.LastSyncUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : "—";
        string statusText = LocalizationService.Format("StatusLastSyncFmt", timeText, _calendarService.LastSyncSummary);
        SyncStatusLabel.Text = statusText;
        PageSyncStatusLabel.Text = statusText;
        SyncNowButton.ToolTip = statusText;
    }

    private string? PickColorHex(string initialHex)
    {
        int rgbInit = 0xFFFFFF;
        if (TryParseRgb(initialHex, out byte ir, out byte ig, out byte ib))
        {
            rgbInit = ir | (ig << 8) | (ib << 16);
        }

        GCHandle customColorsHandle = GCHandle.Alloc(CustomDialogColors, GCHandleType.Pinned);
        try
        {
            var cc = new NativeMethods.CHOOSECOLOR
            {
                lStructSize = Marshal.SizeOf<NativeMethods.CHOOSECOLOR>(),
                hwndOwner = new WindowInteropHelper(this).Handle,
                rgbResult = rgbInit,
                lpCustColors = customColorsHandle.AddrOfPinnedObject(),
                Flags = NativeMethods.CC_RGBINIT | NativeMethods.CC_FULLOPEN | NativeMethods.CC_ANYCOLOR
            };

            if (NativeMethods.ChooseColorW(ref cc))
            {
                byte r = (byte)(cc.rgbResult & 0xFF);
                byte g = (byte)((cc.rgbResult >> 8) & 0xFF);
                byte b = (byte)((cc.rgbResult >> 16) & 0xFF);
                return $"#{r:X2}{g:X2}{b:X2}";
            }
        }
        finally
        {
            customColorsHandle.Free();
        }

        return null;
    }

    private static readonly int[] CustomDialogColors = new int[16];

    private static bool TryParseRgb(string? hex, out byte r, out byte g, out byte b)
    {
        r = 255;
        g = 255;
        b = 255;
        if (!AppConfig.IsValidHexColor(hex))
        {
            return false;
        }

        string digits = hex!.Trim()[1..];
        if (digits.Length == 8)
        {
            digits = digits[2..];
        }

        r = byte.Parse(digits[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        g = byte.Parse(digits[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        b = byte.Parse(digits[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return true;
    }

    private static void UpdateBrushPreview(Border border, string hex)
    {
        if (TryParseRgb(hex, out byte r, out byte g, out byte b))
        {
            border.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        }
    }

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        MessageBoxResult confirm = System.Windows.MessageBox.Show(
            this,
            LocalizationService.Get("ConfirmResetMessage"),
            LocalizationService.Get("ConfirmResetTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        AppConfig defaults = AppConfig.CreateDefault();
        defaults.Language = _workingConfig.Language;
        defaults.Calendars = _workingConfig.Calendars.Select(c => c.Clone()).ToList();
        _workingConfig = defaults;
        LoadFromConfig(_workingConfig);
        EmitPreview();
    }

    private void OnOpenConfigFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _configService.ConfigDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "TaskbarTimeline", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        SyncWorkingConfigFromUi();
        _originalConfig = _workingConfig.Clone();
        _originalSnapshotJson = SerializeConfigSnapshot(_originalConfig);
        ConfigSaved?.Invoke(this, _workingConfig.Clone());
        UpdateSaveCancelVisibility();

        SaveFeedbackText.Text = LocalizationService.Get("StatusSaved");
        _saveFeedbackTimer.Stop();
        _saveFeedbackTimer.Start();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _workingConfig = _originalConfig.Clone();
        LocalizationService.SetLanguage(_workingConfig.Language);
        LoadFromConfig(_workingConfig);
        ApplyLocalization();
        EmitPreview();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        _saveFeedbackTimer.Stop();
        PreviewHoverToggled?.Invoke(this, false);
        LocalizationService.SetLanguage(_originalConfig.Language);
        PreviewConfigChanged?.Invoke(this, _originalConfig.Clone());
    }

    private sealed record ComboOption<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class CalendarRowVm : INotifyPropertyChanged
    {
        private readonly CalendarSourceConfig _model;
        private readonly Action _onChanged;
        private string _statusText;
        private bool _hasCustomStatus;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id => _model.Id;

        public string ShowColLabel => LocalizationService.Get("ColCalShow");
        public string NameColLabel => LocalizationService.Get("ColCalName");
        public string UrlColLabel => LocalizationService.Get("ColCalUrl");

        public string ToggleTip => LocalizationService.Get("TipToggleCalendar");
        public string NameTip => LocalizationService.Get("TipCalendarName");
        public string UrlTip => LocalizationService.Get("TipCalendarUrl");
        public string TestButtonText => LocalizationService.Get("BtnTest");
        public string DeleteButtonText => LocalizationService.Get("BtnDelete");

        public bool IsEnabled
        {
            get => _model.IsEnabled;
            set
            {
                if (_model.IsEnabled != value)
                {
                    _model.IsEnabled = value;
                    OnPropertyChanged();
                    _onChanged();
                }
            }
        }

        public string Name
        {
            get => _model.Name;
            set
            {
                if (_model.Name != value)
                {
                    _model.Name = value;
                    OnPropertyChanged();
                    _onChanged();
                }
            }
        }

        public string Url
        {
            get => _model.Url;
            set
            {
                if (_model.Url != value)
                {
                    _model.Url = value;
                    OnPropertyChanged();
                    _onChanged();
                }
            }
        }

        public string StatusText
        {
            get => _statusText;
            set
            {
                if (_statusText != value)
                {
                    _statusText = value;
                    _hasCustomStatus = true;
                    OnPropertyChanged();
                }
            }
        }

        public CalendarRowVm(CalendarSourceConfig model, string? initialError, Action onChanged)
        {
            _model = model;
            _onChanged = onChanged;
            _statusText = FormatStatus(initialError);
        }

        public void RefreshLocalization(string? currentError)
        {
            OnPropertyChanged(nameof(ShowColLabel));
            OnPropertyChanged(nameof(NameColLabel));
            OnPropertyChanged(nameof(UrlColLabel));
            OnPropertyChanged(nameof(ToggleTip));
            OnPropertyChanged(nameof(NameTip));
            OnPropertyChanged(nameof(UrlTip));
            OnPropertyChanged(nameof(TestButtonText));
            OnPropertyChanged(nameof(DeleteButtonText));
            if (!_hasCustomStatus)
            {
                _statusText = FormatStatus(currentError);
                OnPropertyChanged(nameof(StatusText));
            }
        }

        private static string FormatStatus(string? error) =>
            string.IsNullOrEmpty(error)
                ? LocalizationService.Get("StatusReady")
                : LocalizationService.Format("StatusErrorFmt", error);

        public CalendarSourceConfig ToModel()
        {
            var copy = _model.Clone();
            copy.Normalize();
            return copy;
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
