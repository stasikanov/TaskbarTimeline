using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TaskbarTimeline.Interop;
using TaskbarTimeline.Models;

namespace TaskbarTimeline.Services;

/// <summary>
/// Monitors fullscreen applications on the primary monitor via ABN_FULLSCREENAPP,
/// SHQueryUserNotificationState, and foreground window geometry, enforcing the configured
/// <see cref="FullscreenBehavior"/> without overriding manual tray hide.
/// </summary>
public sealed class FullscreenMonitorService : IDisposable
{
    private static readonly HashSet<string> ShellClassIgnoreSet = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd"
    };

    private readonly Window _window;
    private readonly AppBarController _appBarController;
    private readonly DispatcherTimer _pollTimer;
    private readonly uint _ownPid;

    private FullscreenBehavior _behavior = FullscreenBehavior.SendToBottomThenHide;
    private bool _abnFullscreenActive;
    private bool _isManuallyHidden;
    private bool _isHiddenByFullscreen;
    private bool _isDemotedByFullscreen;
    private bool _disposed;

    public bool IsManuallyHidden => _isManuallyHidden;
    public bool IsHiddenByFullscreen => _isHiddenByFullscreen;

    public event EventHandler<bool>? ManualHideChanged;

    public FullscreenMonitorService(Window window, AppBarController appBarController)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _appBarController = appBarController ?? throw new ArgumentNullException(nameof(appBarController));
        _ownPid = (uint)Environment.ProcessId;

        _appBarController.FullscreenAppChanged += OnAppBarFullscreenChanged;

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(750)
        };
        _pollTimer.Tick += (_, _) => EvaluateState();
    }

    public void Start()
    {
        if (!_disposed)
        {
            _pollTimer.Start();
            EvaluateState();
        }
    }

    public void SetBehavior(FullscreenBehavior behavior)
    {
        _behavior = behavior;
        EvaluateState();
    }

    public void SetManualHidden(bool hidden)
    {
        if (_isManuallyHidden == hidden)
        {
            return;
        }

        _isManuallyHidden = hidden;
        _appBarController.SetSuppressed(hidden);
        ApplyVisibility();
        ManualHideChanged?.Invoke(this, _isManuallyHidden);
    }

    public void ToggleManualHidden() => SetManualHidden(!_isManuallyHidden);

    private void OnAppBarFullscreenChanged(object? sender, bool isFullscreen)
    {
        _abnFullscreenActive = isFullscreen;
        _window.Dispatcher.BeginInvoke(EvaluateState);
    }

    public void EvaluateState()
    {
        if (_disposed)
        {
            return;
        }

        if (_behavior == FullscreenBehavior.Ignore)
        {
            _isHiddenByFullscreen = false;
            if (_isDemotedByFullscreen)
            {
                _isDemotedByFullscreen = false;
                _appBarController.RestoreZOrder(topmost: true);
            }
            ApplyVisibility();
            return;
        }

        bool d3dOrPresentation = false;
        bool busyState = false;
        if (NativeMethods.SHQueryUserNotificationState(out NativeMethods.QUERY_USER_NOTIFICATION_STATE state) == 0)
        {
            d3dOrPresentation = state is NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
            busyState = state == NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY;
        }

        (bool fgCoversTarget, bool fgIsTopmost) = InspectForegroundWindowOnTargetMonitor();
        bool anyFullscreen = _appBarController.IsPrimaryMonitor
            ? _abnFullscreenActive || d3dOrPresentation || busyState || fgCoversTarget
            : fgCoversTarget;

        if (!anyFullscreen)
        {
            _isHiddenByFullscreen = false;
            if (_isDemotedByFullscreen)
            {
                _isDemotedByFullscreen = false;
                _appBarController.RestoreZOrder(topmost: true);
            }
            ApplyVisibility();
            return;
        }

        if (_behavior == FullscreenBehavior.AlwaysHide)
        {
            _isHiddenByFullscreen = true;
            _isDemotedByFullscreen = false;
            ApplyVisibility();
            return;
        }

        // SendToBottomThenHide:
        // Demote to HWND_BOTTOM (non-topmost) first; hide only on hard fullscreen conflicts.
        if (!_isDemotedByFullscreen)
        {
            _isDemotedByFullscreen = true;
            _appBarController.DemoteToBottom();
        }

        bool hardConflict = _appBarController.IsPrimaryMonitor
            ? _abnFullscreenActive || d3dOrPresentation || (fgCoversTarget && fgIsTopmost)
            : fgCoversTarget && (fgIsTopmost || d3dOrPresentation);
        _isHiddenByFullscreen = hardConflict;
        ApplyVisibility();
    }

    private void ApplyVisibility()
    {
        bool shouldBeVisible = !_isManuallyHidden && !_isHiddenByFullscreen;
        Visibility targetVisibility = shouldBeVisible ? Visibility.Visible : Visibility.Hidden;

        if (_window.Visibility != targetVisibility)
        {
            _window.Visibility = targetVisibility;
        }
    }

    private (bool CoversTarget, bool IsTopmost) InspectForegroundWindowOnTargetMonitor()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == NativeMethods.GetDesktopWindow())
        {
            return (false, false);
        }

        IntPtr ownHwnd = new WindowInteropHelper(_window).Handle;
        if (fg == ownHwnd)
        {
            return (false, false);
        }

        if (!NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
        {
            return (false, false);
        }

        NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _ownPid)
        {
            return (false, false);
        }

        string className = NativeMethods.GetWindowClassName(fg);
        if (ShellClassIgnoreSet.Contains(className))
        {
            return (false, false);
        }

        IntPtr targetMonitor = _appBarController.TargetMonitorHandle;
        if (targetMonitor == IntPtr.Zero && ownHwnd != IntPtr.Zero)
        {
            targetMonitor = NativeMethods.MonitorFromWindow(ownHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }
        if (targetMonitor == IntPtr.Zero && _appBarController.IsPrimaryMonitor)
        {
            targetMonitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT(0, 0), NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        }

        IntPtr fgMonitor = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (targetMonitor == IntPtr.Zero || fgMonitor != targetMonitor)
        {
            return (false, false);
        }

        var monInfo = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(targetMonitor, ref monInfo))
        {
            return (false, false);
        }

        if (!NativeMethods.GetWindowRect(fg, out NativeMethods.RECT fgRect))
        {
            return (false, false);
        }

        const int tolerancePx = 2;
        bool covers = fgRect.Left <= monInfo.rcMonitor.Left + tolerancePx &&
                      fgRect.Top <= monInfo.rcMonitor.Top + tolerancePx &&
                      fgRect.Right >= monInfo.rcMonitor.Right - tolerancePx &&
                      fgRect.Bottom >= monInfo.rcMonitor.Bottom - tolerancePx;

        if (!covers)
        {
            return (false, false);
        }

        long exStyle = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_EXSTYLE).ToInt64();
        bool isTopmost = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
        return (true, isTopmost);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pollTimer.Stop();
        _appBarController.FullscreenAppChanged -= OnAppBarFullscreenChanged;
    }
}
