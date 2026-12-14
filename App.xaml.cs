using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Resources;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskbarTimeline.Interop;
using TaskbarTimeline.Models;
using TaskbarTimeline.Services;
using TaskbarTimeline.UI;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TaskbarTimeline;

/// <summary>
/// Application entry point managing single-instance activation, tray icon,
/// global crash logging with safe AppBar cleanup, and live config coordination.
/// </summary>
public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\TaskbarTimeline_SingleInstance_Mutex";
    private const string OpenSettingsEventName = @"Local\TaskbarTimeline_OpenSettings_Event";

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

    private Forms.NotifyIcon? _notifyIcon;
    private Forms.ToolStripMenuItem? _settingsMenuItem;
    private Forms.ToolStripMenuItem? _syncMenuItem;
    private Forms.ToolStripMenuItem? _toggleHideMenuItem;
    private Forms.ToolStripMenuItem? _exitMenuItem;
    private Drawing.Icon? _trayIcon;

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
                // Best-effort signal to existing instance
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
        _calendarService.CalendarsUpdated += (_, _) => Dispatcher.BeginInvoke(UpdateTrayMenuLabels);
        LocalizationService.LanguageChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayMenuLabels);

        SyncTimelineWindows(config);
        SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;

        _configService.ConfigChanged += OnExternalConfigChanged;

        InitializeTrayIcon();
        UpdateTrayMenuLabels();

        _calendarService.StartPeriodicSync(() => _configService.CurrentConfig, config.SyncIntervalMinutes);
        _ = _calendarService.SyncNowAsync(config);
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
            // Never throw inside error logger
        }
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = LoadAppIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, _) => UpdateTrayMenuLabels();

        _settingsMenuItem = new Forms.ToolStripMenuItem(LocalizationService.Get("TraySettings"));
        _settingsMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(OpenSettingsWindow);

        _syncMenuItem = new Forms.ToolStripMenuItem();
        _syncMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(async () =>
        {
            if (_calendarService is not null && _configService is not null)
            {
                await _calendarService.SyncNowAsync(_configService.CurrentConfig);
            }
        });

        _toggleHideMenuItem = new Forms.ToolStripMenuItem();
        _toggleHideMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(ToggleManualHiddenAll);

        _exitMenuItem = new Forms.ToolStripMenuItem(LocalizationService.Get("TrayExit"));
        _exitMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => Shutdown(0));

        menu.Items.Add(_settingsMenuItem);
        menu.Items.Add(_syncMenuItem);
        menu.Items.Add(_toggleHideMenuItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_exitMenuItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "TaskbarTimeline",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(OpenSettingsWindow);
    }

    private void UpdateTrayMenuLabels()
    {
        if (_settingsMenuItem is not null)
        {
            _settingsMenuItem.Text = LocalizationService.Get("TraySettings");
        }

        if (_syncMenuItem is not null && _calendarService is not null)
        {
            string lastSync = _calendarService.LastSyncUtc.HasValue
                ? _calendarService.LastSyncUtc.Value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
                : LocalizationService.Get("TrayNever");
            _syncMenuItem.Text = LocalizationService.Format("TraySyncNowWithTime", lastSync);
        }

        if (_toggleHideMenuItem is not null)
        {
            _toggleHideMenuItem.Text = _isManuallyHidden
                ? LocalizationService.Get("TrayShow")
                : LocalizationService.Get("TrayHide");
        }

        if (_exitMenuItem is not null)
        {
            _exitMenuItem.Text = LocalizationService.Get("TrayExit");
        }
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
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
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

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            StreamResourceInfo? info = GetResourceStream(new Uri("pack://application:,,,/Resources/app.ico"));
            if (info?.Stream is not null)
            {
                using Stream s = info.Stream;
                return new Drawing.Icon(s);
            }
        }
        catch
        {
            // Fallback below
        }

        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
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

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _trayIcon?.Dispose();
        _trayIcon = null;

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
