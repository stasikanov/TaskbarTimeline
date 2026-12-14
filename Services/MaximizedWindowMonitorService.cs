using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TaskbarTimeline.Interop;

namespace TaskbarTimeline.Services;

/// <summary>
/// Watches Win32 window state changes via SetWinEventHook + a 400ms safety poll timer and checks
/// whether any non-cloaked visible application window (or bottom-snapped layout) on the bar's
/// assigned monitor is maximized or covers the work area above the taskbar.
/// </summary>
public sealed class MaximizedWindowMonitorService : IDisposable
{
    private static readonly HashSet<string> ShellClassIgnoreSet = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "TaskListThumbnailWnd",
        "NotifyIconOverflowWindow",
        "ForegroundStaging"
    };

    private readonly Window _window;
    private readonly AppBarController _appBarController;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _pollTimer;
    private readonly NativeMethods.WinEventDelegate _winEventCallback;

    private IntPtr _systemHook;
    private IntPtr _objectHook;
    private bool _hasMaximizedWindow;
    private bool _disposed;

    public bool HasMaximizedWindow => _hasMaximizedWindow;

    public event EventHandler<bool>? MaximizedStateChanged;

    public MaximizedWindowMonitorService(Window window, AppBarController appBarController)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _appBarController = appBarController ?? throw new ArgumentNullException(nameof(appBarController));
        _winEventCallback = OnWinEvent;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Normal, _window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            EvaluateNow();
        };

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _pollTimer.Tick += (_, _) => EvaluateNow();
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        if (_systemHook == IntPtr.Zero)
        {
            _systemHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_DESKTOPSWITCH,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        if (_objectHook == IntPtr.Zero)
        {
            _objectHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_DESTROY,
                NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        _pollTimer.Start();
        EvaluateNow();
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed)
        {
            return;
        }

        bool isDesktopSwitch = eventType == NativeMethods.EVENT_SYSTEM_DESKTOPSWITCH;
        if (!isDesktopSwitch)
        {
            if (hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
            {
                return;
            }
        }

        if (eventType is not (NativeMethods.EVENT_SYSTEM_FOREGROUND
            or NativeMethods.EVENT_SYSTEM_MOVESIZEEND
            or NativeMethods.EVENT_SYSTEM_SWITCHEND
            or NativeMethods.EVENT_SYSTEM_MINIMIZESTART
            or NativeMethods.EVENT_SYSTEM_MINIMIZEEND
            or NativeMethods.EVENT_SYSTEM_DESKTOPSWITCH
            or NativeMethods.EVENT_OBJECT_DESTROY
            or NativeMethods.EVENT_OBJECT_SHOW
            or NativeMethods.EVENT_OBJECT_HIDE
            or NativeMethods.EVENT_OBJECT_LOCATIONCHANGE))
        {
            return;
        }

        _window.Dispatcher.BeginInvoke(ScheduleCoalescedEvaluation);
    }

    private void ScheduleCoalescedEvaluation()
    {
        if (_disposed)
        {
            return;
        }

        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    public void EvaluateNow()
    {
        if (_disposed)
        {
            return;
        }

        bool found = DetectMaximizedWindowOnTargetMonitor();
        if (found != _hasMaximizedWindow)
        {
            _hasMaximizedWindow = found;
            if (_window.Dispatcher.CheckAccess())
            {
                MaximizedStateChanged?.Invoke(this, found);
            }
            else
            {
                _window.Dispatcher.BeginInvoke(() => MaximizedStateChanged?.Invoke(this, found));
            }
        }
    }

    private bool DetectMaximizedWindowOnTargetMonitor()
    {
        IntPtr ownHwnd = new WindowInteropHelper(_window).Handle;
        IntPtr targetMonitor = _appBarController.TargetMonitorHandle;
        if (targetMonitor == IntPtr.Zero && ownHwnd != IntPtr.Zero)
        {
            targetMonitor = NativeMethods.MonitorFromWindow(ownHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }
        if (targetMonitor == IntPtr.Zero && _appBarController.IsPrimaryMonitor)
        {
            targetMonitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT(0, 0), NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        }
        if (targetMonitor == IntPtr.Zero)
        {
            return false;
        }

        var monInfo = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(targetMonitor, ref monInfo))
        {
            return false;
        }

        bool found = false;
        var bottomEdgeIntervals = new List<(int Left, int Right)>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (hWnd == ownHwnd)
            {
                return true;
            }

            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
            {
                return true;
            }

            if (NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return true;
            }

            long exStyle = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            {
                return true;
            }

            string className = NativeMethods.GetWindowClassName(hWnd);
            if (ShellClassIgnoreSet.Contains(className))
            {
                return true;
            }

            NativeMethods.RECT rect = GetVisibleWindowRect(hWnd);
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return true;
            }

            IntPtr winMonitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            int cx = rect.Left + rect.Width / 2;
            int cy = rect.Top + rect.Height / 2;
            bool centerInsideMonitor = cx >= monInfo.rcMonitor.Left && cx < monInfo.rcMonitor.Right &&
                                       cy >= monInfo.rcMonitor.Top && cy < monInfo.rcMonitor.Bottom;

            if (winMonitor != targetMonitor && !centerInsideMonitor)
            {
                return true;
            }

            if (NativeMethods.IsZoomed(hWnd))
            {
                found = true;
                return false;
            }

            var wp = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            if (NativeMethods.GetWindowPlacement(hWnd, ref wp) && wp.showCmd == NativeMethods.SW_SHOWMAXIMIZED)
            {
                found = true;
                return false;
            }

            if (IsRectCoveringWorkArea(rect, monInfo.rcWork))
            {
                found = true;
                return false;
            }

            if (rect.Bottom >= monInfo.rcWork.Bottom - 24 &&
                rect.Height >= monInfo.rcWork.Height * 0.50)
            {
                int left = Math.Max(monInfo.rcWork.Left, rect.Left);
                int right = Math.Min(monInfo.rcWork.Right, rect.Right);
                if (right > left)
                {
                    bottomEdgeIntervals.Add((left, right));
                }
            }

            return true;
        }, IntPtr.Zero);

        if (found)
        {
            return true;
        }

        return ComputeMergedCoverageRatio(bottomEdgeIntervals, monInfo.rcWork.Left, monInfo.rcWork.Right) >= 0.90;
    }

    private static NativeMethods.RECT GetVisibleWindowRect(IntPtr hWnd)
    {
        if (NativeMethods.DwmGetWindowAttribute(
                hWnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out NativeMethods.RECT extended,
                Marshal.SizeOf<NativeMethods.RECT>()) == 0 &&
            extended.Width > 0 &&
            extended.Height > 0)
        {
            return extended;
        }

        if (NativeMethods.GetWindowRect(hWnd, out NativeMethods.RECT raw))
        {
            return raw;
        }

        return default;
    }

    internal static bool IsRectCoveringWorkArea(NativeMethods.RECT rect, NativeMethods.RECT work)
    {
        return IsBoundsCoveringWorkArea(rect.Left, rect.Top, rect.Right, rect.Bottom, work.Left, work.Top, work.Right, work.Bottom);
    }

    public static bool IsBoundsCoveringWorkArea(
        int rectLeft,
        int rectTop,
        int rectRight,
        int rectBottom,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom)
    {
        int rectWidth = rectRight - rectLeft;
        int rectHeight = rectBottom - rectTop;
        int workWidth = workRight - workLeft;
        int workHeight = workBottom - workTop;
        if (workWidth <= 0 || workHeight <= 0 || rectWidth <= 0 || rectHeight <= 0)
        {
            return false;
        }

        int clippedLeft = Math.Max(workLeft, rectLeft);
        int clippedRight = Math.Min(workRight, rectRight);
        int clippedTop = Math.Max(workTop, rectTop);
        int clippedBottom = Math.Min(workBottom, rectBottom);

        if (clippedRight <= clippedLeft || clippedBottom <= clippedTop)
        {
            return false;
        }

        double widthRatio = (double)(clippedRight - clippedLeft) / workWidth;
        double heightRatio = (double)(clippedBottom - clippedTop) / workHeight;

        return widthRatio >= 0.92 &&
               heightRatio >= 0.90 &&
               rectLeft <= workLeft + 24 &&
               rectRight >= workRight - 24 &&
               rectTop <= workTop + 24 &&
               rectBottom >= workBottom - 24;
    }

    public static double ComputeMergedCoverageRatio(IReadOnlyList<(int Left, int Right)> intervals, int workLeft, int workRight)
    {
        int totalWidth = workRight - workLeft;
        if (totalWidth <= 0 || intervals.Count == 0)
        {
            return 0.0;
        }

        var clamped = new List<(int Left, int Right)>(intervals.Count);
        foreach ((int l, int r) in intervals)
        {
            int cl = Math.Max(workLeft, l);
            int cr = Math.Min(workRight, r);
            if (cr > cl)
            {
                clamped.Add((cl, cr));
            }
        }

        if (clamped.Count == 0)
        {
            return 0.0;
        }

        clamped.Sort((a, b) => a.Left.CompareTo(b.Left));

        long covered = 0;
        int curStart = clamped[0].Left;
        int curEnd = clamped[0].Right;

        for (int i = 1; i < clamped.Count; i++)
        {
            (int nextStart, int nextEnd) = clamped[i];
            if (nextStart <= curEnd)
            {
                curEnd = Math.Max(curEnd, nextEnd);
            }
            else
            {
                covered += curEnd - curStart;
                curStart = nextStart;
                curEnd = nextEnd;
            }
        }

        covered += curEnd - curStart;
        return Math.Clamp((double)covered / totalWidth, 0.0, 1.0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Stop();
        _pollTimer.Stop();

        if (_systemHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_systemHook);
            _systemHook = IntPtr.Zero;
        }

        if (_objectHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_objectHook);
            _objectHook = IntPtr.Zero;
        }
    }
}
