using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TaskbarTimeline.Interop;

internal sealed record MonitorDescriptor(
    string DeviceName,
    bool IsPrimary,
    IntPtr Handle,
    NativeMethods.RECT MonitorRect,
    NativeMethods.RECT WorkRect,
    double DpiScale);

internal static class MonitorEnumerator
{
    public static IReadOnlyList<MonitorDescriptor> GetAllMonitors()
    {
        var list = new List<MonitorDescriptor>();
        NativeMethods.EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFOEX
                {
                    cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
                };
                if (NativeMethods.GetMonitorInfoEx(hMonitor, ref info))
                {
                    bool isPrimary = (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0;
                    double dpiScale = QueryMonitorDpiScale(hMonitor);
                    string deviceName = string.IsNullOrWhiteSpace(info.szDevice)
                        ? (isPrimary ? "PRIMARY" : $"MONITOR_{list.Count + 1}")
                        : info.szDevice;
                    list.Add(new MonitorDescriptor(deviceName, isPrimary, hMonitor, info.rcMonitor, info.rcWork, dpiScale));
                }
                return true;
            },
            IntPtr.Zero);

        if (list.Count == 0)
        {
            IntPtr hMon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT(0, 0), NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref info))
            {
                list.Add(new MonitorDescriptor("PRIMARY", true, hMon, info.rcMonitor, info.rcWork, QueryMonitorDpiScale(hMon)));
            }
            else
            {
                list.Add(new MonitorDescriptor(
                    "PRIMARY",
                    true,
                    IntPtr.Zero,
                    new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
                    new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 },
                    1.0));
            }
        }

        return list
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.MonitorRect.Left)
            .ThenBy(m => m.MonitorRect.Top)
            .ToList();
    }

    public static bool TryFindMonitor(bool isPrimary, string? deviceName, out MonitorDescriptor monitor)
    {
        IReadOnlyList<MonitorDescriptor> all = GetAllMonitors();
        if (isPrimary)
        {
            monitor = all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
            return true;
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            MonitorDescriptor? match = all.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                monitor = match;
                return true;
            }
        }

        monitor = default!;
        return false;
    }

    private static double QueryMonitorDpiScale(IntPtr hMonitor)
    {
        if (hMonitor != IntPtr.Zero)
        {
            try
            {
                if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                {
                    return dpiX / 96.0;
                }
            }
            catch
            {
                // Fallback below
            }
        }
        return 1.0;
    }
}

/// <summary>
/// Manages Win32 AppBar registration (ABE_BOTTOM on primary monitor) or docked taskbar
/// positioning on secondary monitors, DPI-aware geometry, hover expansion, and shell messages.
/// </summary>
public sealed class AppBarController : IDisposable
{
    private readonly Window _window;
    private readonly bool _isPrimaryMonitor;
    private readonly string? _targetDeviceName;
    private IntPtr _hwnd;
    private IntPtr _targetMonitorHandle;
    private HwndSource? _hwndSource;
    private int _callbackMessage;
    private int _taskbarCreatedMessage;
    private bool _isRegistered;
    private bool _isUpdatingPosition;
    private bool _isSuppressed;
    private bool _disposed;

    private double _lastIdleHeightDip = 2.0;
    private double _lastTaskbarOffsetYDip;
    private double _lastIdleVisualHeightDip = 6.0;
    private bool _isHoverExpanded;
    private double _lastHoverHeightDip = 56.0;

    private int _appBarLeftPhys;
    private int _appBarWidthPhys;
    private int _appBarBottomPhys;
    private int _reservedHeightPhys;
    private int _idleVisualHeightPhys;
    private double _dpiScale = 1.0;

    public event EventHandler<bool>? FullscreenAppChanged;
    public event EventHandler? DisplayOrThemeChanged;

    public bool IsPrimaryMonitor => _isPrimaryMonitor;
    public string? TargetDeviceName => _targetDeviceName;
    public IntPtr TargetMonitorHandle => _targetMonitorHandle;
    public bool IsRegistered => _isRegistered;
    public double DpiScale => _dpiScale;

    public AppBarController(Window window, bool isPrimaryMonitor = true, string? targetDeviceName = null)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _isPrimaryMonitor = isPrimaryMonitor;
        _targetDeviceName = targetDeviceName;
    }

    /// <summary>
    /// Initializes HWND styles, hooks WndProc, and registers the AppBar with Windows Shell.
    /// Must be called after the window handle is created (e.g., SourceInitialized).
    /// </summary>
    public void AttachAndRegister()
    {
        if (_disposed)
        {
            return;
        }

        _hwnd = new WindowInteropHelper(_window).EnsureHandle();
        ApplyNonActivatingToolStyles(_hwnd);

        if (_hwndSource is null)
        {
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
        }

        if (_isPrimaryMonitor && _callbackMessage == 0)
        {
            _callbackMessage = NativeMethods.RegisterWindowMessage("TaskbarTimeline_AppBarCallback");
            if (_callbackMessage == 0)
            {
                _callbackMessage = NativeMethods.WM_USER + 42;
            }
        }

        if (_taskbarCreatedMessage == 0)
        {
            _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        }

        if (_isPrimaryMonitor)
        {
            RegisterAppBar();
        }
    }

    private static void ApplyNonActivatingToolStyles(IntPtr hwnd)
    {
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    private void RegisterAppBar()
    {
        if (!_isPrimaryMonitor || _hwnd == IntPtr.Zero || _isRegistered)
        {
            return;
        }

        var abd = CreateAppBarData();
        UIntPtr result = NativeMethods.SHAppBarMessage(NativeMethods.ABM_NEW, ref abd);
        _isRegistered = result != UIntPtr.Zero;
    }

    /// <summary>
    /// Reserves (idleHeightDip + taskbarOffsetYDip) at the bottom of the primary monitor's
    /// work area via SHAppBarMessage, or docks directly above the target secondary taskbar via SetWindowPos.
    /// </summary>
    public void UpdateAppBarPosition(double idleHeightDip, double taskbarOffsetYDip, double idleVisualHeightDip)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        _lastIdleHeightDip = Math.Max(1.0, idleHeightDip);
        _lastTaskbarOffsetYDip = Math.Max(0.0, taskbarOffsetYDip);
        _lastIdleVisualHeightDip = Math.Max(_lastIdleHeightDip, idleVisualHeightDip);

        if (_isSuppressed || _isUpdatingPosition)
        {
            return;
        }

        _isUpdatingPosition = true;
        try
        {
            if (!MonitorEnumerator.TryFindMonitor(_isPrimaryMonitor, _targetDeviceName, out MonitorDescriptor monitor))
            {
                return;
            }

            _targetMonitorHandle = monitor.Handle;

            double dpiScale = monitor.DpiScale;
            if (dpiScale <= 0)
            {
                uint winDpi = NativeMethods.GetDpiForWindow(_hwnd);
                dpiScale = winDpi > 0 ? winDpi / 96.0 : 1.0;
            }
            _dpiScale = dpiScale;

            _reservedHeightPhys = Math.Max(1, (int)Math.Round((_lastIdleHeightDip + _lastTaskbarOffsetYDip) * _dpiScale));
            _idleVisualHeightPhys = Math.Max(_reservedHeightPhys, (int)Math.Round((_lastIdleVisualHeightDip + _lastTaskbarOffsetYDip) * _dpiScale));

            if (_isPrimaryMonitor)
            {
                if (!_isRegistered)
                {
                    RegisterAppBar();
                }

                var abd = CreateAppBarData();
                abd.uEdge = NativeMethods.ABE_BOTTOM;
                abd.rc = new NativeMethods.RECT
                {
                    Left = monitor.MonitorRect.Left,
                    Right = monitor.MonitorRect.Right,
                    Bottom = monitor.MonitorRect.Bottom,
                    Top = monitor.MonitorRect.Bottom - _reservedHeightPhys
                };

                NativeMethods.SHAppBarMessage(NativeMethods.ABM_QUERYPOS, ref abd);
                abd.rc.Top = abd.rc.Bottom - _reservedHeightPhys;
                NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETPOS, ref abd);

                _appBarLeftPhys = abd.rc.Left;
                _appBarWidthPhys = Math.Max(1, abd.rc.Right - abd.rc.Left);
                _appBarBottomPhys = abd.rc.Bottom;
            }
            else
            {
                _appBarLeftPhys = monitor.MonitorRect.Left;
                _appBarWidthPhys = Math.Max(1, monitor.MonitorRect.Width);
                _appBarBottomPhys = monitor.WorkRect.Bottom;
            }

            if (_isHoverExpanded)
            {
                ApplyHoverWindowPos(_lastHoverHeightDip, _lastTaskbarOffsetYDip, isExpanded: true);
            }
            else
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeMethods.HWND_TOPMOST,
                    _appBarLeftPhys,
                    _appBarBottomPhys - _idleVisualHeightPhys,
                    _appBarWidthPhys,
                    _idleVisualHeightPhys,
                    NativeMethods.SWP_NOACTIVATE);
            }
        }
        finally
        {
            _isUpdatingPosition = false;
        }
    }

    /// <summary>
    /// Expands or collapses the timeline window upward from the AppBar bottom without
    /// modifying Windows work-area reservation (never calls ABM_SETPOS).
    /// </summary>
    public void SetHoverGeometry(double hoverHeightDip, double taskbarOffsetYDip, bool isExpanded)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        _isHoverExpanded = isExpanded;
        _lastHoverHeightDip = Math.Max(1.0, hoverHeightDip);
        _lastTaskbarOffsetYDip = Math.Max(0.0, taskbarOffsetYDip);

        ApplyHoverWindowPos(_lastHoverHeightDip, _lastTaskbarOffsetYDip, isExpanded);
    }

    private void ApplyHoverWindowPos(double hoverHeightDip, double taskbarOffsetYDip, bool isExpanded)
    {
        if (_appBarWidthPhys <= 0)
        {
            return;
        }

        if (isExpanded)
        {
            int hoverPhys = Math.Max(_reservedHeightPhys, (int)Math.Round((hoverHeightDip + taskbarOffsetYDip) * _dpiScale));
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                _appBarLeftPhys,
                _appBarBottomPhys - hoverPhys,
                _appBarWidthPhys,
                hoverPhys,
                NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                _appBarLeftPhys,
                _appBarBottomPhys - _idleVisualHeightPhys,
                _appBarWidthPhys,
                _idleVisualHeightPhys,
                NativeMethods.SWP_NOACTIVATE);
        }
    }

    /// <summary>
    /// Suppresses (unregisters) or restores the AppBar reservation without disposing the controller.
    /// Used when the user manually hides or shows the timeline from the tray menu.
    /// </summary>
    public void SetSuppressed(bool suppressed)
    {
        if (_disposed || _isSuppressed == suppressed)
        {
            return;
        }

        _isSuppressed = suppressed;
        if (suppressed)
        {
            Unregister();
        }
        else
        {
            UpdateAppBarPosition(_lastIdleHeightDip, _lastTaskbarOffsetYDip, _lastIdleVisualHeightDip);
        }
    }

    public void DemoteToBottom()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_BOTTOM,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public void RestoreZOrder(bool topmost)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Idempotently removes the AppBar registration from Windows Shell.
    /// </summary>
    public void Unregister()
    {
        if (_hwnd == IntPtr.Zero || !_isRegistered)
        {
            return;
        }

        var abd = CreateAppBarData();
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref abd);
        _isRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        if (_callbackMessage != 0 && msg == _callbackMessage)
        {
            int notifyCode = wParam.ToInt32();
            switch (notifyCode)
            {
                case NativeMethods.ABN_POSCHANGED:
                    if (!_isSuppressed && !_isUpdatingPosition)
                    {
                        UpdateAppBarPosition(_lastIdleHeightDip, _lastTaskbarOffsetYDip, _lastIdleVisualHeightDip);
                    }
                    break;
                case NativeMethods.ABN_FULLSCREENAPP:
                    FullscreenAppChanged?.Invoke(this, lParam != IntPtr.Zero);
                    break;
            }
            handled = true;
            return IntPtr.Zero;
        }

        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            _isRegistered = false;
            if (!_isSuppressed)
            {
                if (_isPrimaryMonitor)
                {
                    RegisterAppBar();
                }
                UpdateAppBarPosition(_lastIdleHeightDip, _lastTaskbarOffsetYDip, _lastIdleVisualHeightDip);
            }
            DisplayOrThemeChanged?.Invoke(this, EventArgs.Empty);
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_DISPLAYCHANGE ||
            msg == NativeMethods.WM_DPICHANGED ||
            msg == NativeMethods.WM_SETTINGCHANGE ||
            msg == NativeMethods.WM_DWMCOLORIZATIONCOLORCHANGED)
        {
            if (!_isSuppressed && (msg == NativeMethods.WM_DISPLAYCHANGE || msg == NativeMethods.WM_DPICHANGED))
            {
                UpdateAppBarPosition(_lastIdleHeightDip, _lastTaskbarOffsetYDip, _lastIdleVisualHeightDip);
            }
            DisplayOrThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        return IntPtr.Zero;
    }

    private NativeMethods.APPBARDATA CreateAppBarData() => new()
    {
        cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = _callbackMessage
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Unregister();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }
}
