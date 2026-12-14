using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskbarTimeline.Interop;
using TaskbarTimeline.Models;
using TaskbarTimeline.Services;
using TaskbarTimeline.UI;

namespace TaskbarTimeline;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\TaskbarTimeline_SingleInstance_Mutex";
    private const string OpenSettingsEventName = @"Local\TaskbarTimeline_OpenSettings_Event";

    private const uint TrayCmdSettings = 1;
    private const uint TrayCmdSync = 2;
    private const uint TrayCmdToggleHide = 3;
    private const uint TrayCmdExit = 4;

    private Mutex? _instanceMutex;
    private EventWaitHandle? _openSettingsEvent;
    private RegisteredWaitHandle? _waitHandle;

    private ConfigService? _configService;
    private IcsCalendarService? _calendarService;
    private readonly List<TimelineWindow> _timelineWindows = new();
    private AppConfig? _activeDisplayConfig;
    private bool _isManuallyHidden;
    private bool _isPreviewHoverPinned;
    private SettingsWindow? _settingsWindow;

    private TrayIconController? _trayController;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using EventWaitHandle signal = EventWaitHandle.OpenExisting(OpenSettingsEventName);
                signal.Set();
            }
            catch
            {
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        RegisterGlobalExceptionHandlers();

        _openSettingsEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, OpenSettingsEventName);
        _waitHandle = ThreadPool.RegisterWaitForSingleObject(
            _openSettingsEvent,
            (_, _) => Dispatcher.BeginInvoke(OpenSettingsWindow),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        _configService = new ConfigService();
        AppPaths.EnsureDirectories();
        AppConfig config = _configService.Load();
        LocalizationService.SetLanguage(config.Language);
        AutostartService.SetEnabled(config.AutostartEnabled);

        _calendarService = new IcsCalendarService();
        _calendarService.CalendarsUpdated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            UpdateTrayMenuLabels();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => MemoryTrimHelper.TrimMemory(aggressive: false));
        });
        LocalizationService.LanguageChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayMenuLabels);

        SyncTimelineWindows(config);
        SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;

        _configService.ConfigChanged += OnExternalConfigChanged;

        InitializeTrayIcon();
        UpdateTrayMenuLabels();

        _calendarService.StartPeriodicSync(() => _configService.CurrentConfig, config.SyncIntervalMinutes);
        _ = _calendarService.SyncNowAsync(config);
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => MemoryTrimHelper.TrimMemory(aggressive: false));
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        LogError("DomainUnhandledException", e.ExceptionObject as Exception);
        if (e.IsTerminating)
        {
            foreach (TimelineWindow win in _timelineWindows)
            {
                win.UnregisterAppBarSafely();
            }
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogError("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void LogError(string source, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDirectory);
            string entry = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {source}: {ex}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(AppPaths.ErrorLogPath, entry);
        }
        catch
        {
        }
    }

    private void InitializeTrayIcon()
    {
        _trayController = new TrayIconController(
            "TaskbarTimeline",
            BuildTrayMenuItems,
            OnTrayCommand,
            () => Dispatcher.BeginInvoke(OpenSettingsWindow));
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenuItems()
    {
        string settingsLabel = LocalizationService.Get("TraySettings");
        string lastSync = _calendarService?.LastSyncUtc.HasValue == true
            ? _calendarService.LastSyncUtc.Value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
            : LocalizationService.Get("TrayNever");
        string syncLabel = LocalizationService.Format("TraySyncNowWithTime", lastSync);
        string toggleLabel = _isManuallyHidden
            ? LocalizationService.Get("TrayShow")
            : LocalizationService.Get("TrayHide");
        string exitLabel = LocalizationService.Get("TrayExit");

        return
        [
            new TrayMenuItem(TrayCmdSettings, settingsLabel),
            new TrayMenuItem(TrayCmdSync, syncLabel),
            new TrayMenuItem(TrayCmdToggleHide, toggleLabel),
            new TrayMenuItem(0, string.Empty, IsSeparator: true),
            new TrayMenuItem(TrayCmdExit, exitLabel)
        ];
    }

    private void OnTrayCommand(uint commandId)
    {
        switch (commandId)
        {
            case TrayCmdSettings:
                Dispatcher.BeginInvoke(OpenSettingsWindow);
                break;
            case TrayCmdSync:
                Dispatcher.BeginInvoke(async () =>
                {
                    if (_calendarService is not null && _configService is not null)
                    {
                        await _calendarService.SyncNowAsync(_configService.CurrentConfig);
                    }
                });
                break;
            case TrayCmdToggleHide:
                Dispatcher.BeginInvoke(ToggleManualHiddenAll);
                break;
            case TrayCmdExit:
                Dispatcher.BeginInvoke(() => Shutdown(0));
                break;
        }
    }

    private void UpdateTrayMenuLabels()
    {
    }

    private void ToggleManualHiddenAll()
    {
        _isManuallyHidden = !_isManuallyHidden;
        foreach (TimelineWindow win in _timelineWindows)
        {
            win.FullscreenMonitor.SetManualHidden(_isManuallyHidden);
        }
        UpdateTrayMenuLabels();
    }

    private void OnAnyWindowManualHideChanged(object? sender, bool hidden)
    {
        Dispatcher.BeginInvoke(UpdateTrayMenuLabels);
    }

    private void OnSystemDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_activeDisplayConfig is not null)
            {
                SyncTimelineWindows(_activeDisplayConfig);
            }
            else if (_configService is not null)
            {
                SyncTimelineWindows(_configService.CurrentConfig);
            }
        });
    }

    private void SyncTimelineWindows(AppConfig config)
    {
        if (_calendarService is null)
        {
            return;
        }

        _activeDisplayConfig = config.Clone();
        _activeDisplayConfig.Normalize();

        IReadOnlyList<MonitorDescriptor> allMonitors = MonitorEnumerator.GetAllMonitors();
        MonitorDescriptor primaryMonitor = allMonitors.FirstOrDefault(m => m.IsPrimary) ?? allMonitors[0];

        var desiredMonitors = new List<MonitorDescriptor> { primaryMonitor };
        if (_activeDisplayConfig.DisplayMode == MonitorDisplayMode.AllMonitors)
        {
            desiredMonitors.AddRange(allMonitors.Where(m => !m.IsPrimary));
        }

        for (int i = _timelineWindows.Count - 1; i >= 0; i--)
        {
            TimelineWindow existing = _timelineWindows[i];
            bool stillNeeded = desiredMonitors.Any(m => MatchesWindow(existing, m));
            if (!stillNeeded)
            {
                existing.FullscreenMonitor.ManualHideChanged -= OnAnyWindowManualHideChanged;
                existing.UnregisterAppBarSafely();
                existing.Close();
                _timelineWindows.RemoveAt(i);
            }
        }

        foreach (MonitorDescriptor monitor in desiredMonitors)
        {
            TimelineWindow? existing = _timelineWindows.FirstOrDefault(w => MatchesWindow(w, monitor));
            if (existing is not null)
            {
                existing.ApplyConfig(_activeDisplayConfig);
            }
            else
            {
                var created = new TimelineWindow(_activeDisplayConfig, _calendarService, monitor.IsPrimary, monitor.DeviceName);
                created.FullscreenMonitor.ManualHideChanged += OnAnyWindowManualHideChanged;
                _timelineWindows.Add(created);
                created.Show();

                if (_isManuallyHidden)
                {
                    created.FullscreenMonitor.SetManualHidden(true);
                }
                if (_isPreviewHoverPinned)
                {
                    created.SetPreviewHoverPinned(true);
                }
            }
        }
    }

    private static bool MatchesWindow(TimelineWindow window, MonitorDescriptor monitor)
    {
        if (window.IsPrimaryMonitor && monitor.IsPrimary)
        {
            return true;
        }

        if (!window.IsPrimaryMonitor && !monitor.IsPrimary)
        {
            return string.Equals(window.TargetDeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private void OpenSettingsWindow()
    {
        if (_configService is null || _calendarService is null || _timelineWindows.Count == 0)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_configService.CurrentConfig, _configService, _calendarService);
        _settingsWindow.PreviewHoverToggled += (_, pinned) =>
        {
            _isPreviewHoverPinned = pinned;
            foreach (TimelineWindow win in _timelineWindows)
            {
                win.SetPreviewHoverPinned(pinned);
            }
        };
        _settingsWindow.PreviewConfigChanged += (_, previewCfg) =>
        {
            LocalizationService.SetLanguage(previewCfg.Language);
            SyncTimelineWindows(previewCfg);
        };
        _settingsWindow.ConfigSaved += (_, savedCfg) =>
        {
            LocalizationService.SetLanguage(savedCfg.Language);
            _configService.Save(savedCfg);
            AutostartService.SetEnabled(savedCfg.AutostartEnabled);
            _calendarService.UpdateSyncInterval(savedCfg.SyncIntervalMinutes);
            SyncTimelineWindows(savedCfg);
            _ = _calendarService.SyncNowAsync(savedCfg);
        };
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => MemoryTrimHelper.TrimMemory(aggressive: true));
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnExternalConfigChanged(object? sender, AppConfig reloaded)
    {
        Dispatcher.BeginInvoke(() =>
        {
            LocalizationService.SetLanguage(reloaded.Language);
            AutostartService.SetEnabled(reloaded.AutostartEnabled);
            _calendarService?.UpdateSyncInterval(reloaded.SyncIntervalMinutes);
            SyncTimelineWindows(reloaded);
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_waitHandle is not null && _openSettingsEvent is not null)
        {
            _waitHandle.Unregister(_openSettingsEvent);
            _waitHandle = null;
        }

        if (_openSettingsEvent is not null)
        {
            _openSettingsEvent.Dispose();
            _openSettingsEvent = null;
        }

        _trayController?.Dispose();
        _trayController = null;

        SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;

        foreach (TimelineWindow win in _timelineWindows)
        {
            win.FullscreenMonitor.ManualHideChanged -= OnAnyWindowManualHideChanged;
            win.UnregisterAppBarSafely();
            win.Close();
        }
        _timelineWindows.Clear();

        _calendarService?.Dispose();
        _calendarService = null;

        _configService?.Dispose();
        _configService = null;

        if (_instanceMutex is not null)
        {
            try
            {
                _instanceMutex.ReleaseMutex();
            }
            catch
            {
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        base.OnExit(e);
    }
}
