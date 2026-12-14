using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TaskbarTimeline.Interop;

internal sealed record TrayMenuItem(uint CommandId, string Text, bool IsSeparator = false);

internal sealed class TrayIconController : IDisposable
{
    private const uint TrayIconId = 1;
    private const uint CallbackMessage = NativeMethods.WM_USER + 201;

    private readonly string _tooltip;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menuProvider;
    private readonly Action<uint> _onCommand;
    private readonly Action _onDoubleClick;
    private readonly HwndSource _hwndSource;
    private readonly IntPtr _hwnd;
    private readonly int _taskbarCreatedMessage;
    private readonly IntPtr _iconHandle;
    private readonly bool _ownsIcon;
    private bool _disposed;

    public TrayIconController(
        string tooltip,
        Func<IReadOnlyList<TrayMenuItem>> menuProvider,
        Action<uint> onCommand,
        Action onDoubleClick)
    {
        _tooltip = tooltip;
        _menuProvider = menuProvider;
        _onCommand = onCommand;
        _onDoubleClick = onDoubleClick;

        var parameters = new HwndSourceParameters("TaskbarTimelineTrayHost")
        {
            ParentWindow = NativeMethods.HWND_MESSAGE,
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwnd = _hwndSource.Handle;
        _hwndSource.AddHook(WndProc);

        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");

        IntPtr extracted = IntPtr.Zero;
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            NativeMethods.ExtractIconExW(exePath, 0, IntPtr.Zero, out extracted, 1);
        }

        if (extracted != IntPtr.Zero)
        {
            _iconHandle = extracted;
            _ownsIcon = true;
        }
        else
        {
            _iconHandle = NativeMethods.LoadIconW(IntPtr.Zero, NativeMethods.IDI_APPLICATION);
            _ownsIcon = false;
        }

        AddOrUpdateIcon(NativeMethods.NIM_ADD);
    }

    private void AddOrUpdateIcon(uint message)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        var nid = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = CallbackMessage,
            hIcon = _iconHandle,
            szTip = _tooltip
        };

        NativeMethods.Shell_NotifyIconW(message, ref nid);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            AddOrUpdateIcon(NativeMethods.NIM_ADD);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == CallbackMessage)
        {
            int mouseMsg = unchecked((int)(lParam.ToInt64() & 0xFFFF));
            if (mouseMsg == NativeMethods.WM_LBUTTONDBLCLK)
            {
                _onDoubleClick();
                handled = true;
                return IntPtr.Zero;
            }

            if (mouseMsg == NativeMethods.WM_RBUTTONUP || mouseMsg == NativeMethods.WM_CONTEXTMENU)
            {
                ShowContextMenu();
                handled = true;
                return IntPtr.Zero;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        IntPtr hMenu = NativeMethods.CreatePopupMenu();
        if (hMenu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            IReadOnlyList<TrayMenuItem> items = _menuProvider();
            foreach (TrayMenuItem item in items)
            {
                if (item.IsSeparator)
                {
                    NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
                }
                else
                {
                    NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_STRING, new UIntPtr(item.CommandId), item.Text);
                }
            }

            NativeMethods.GetCursorPos(out NativeMethods.POINT pt);
            NativeMethods.SetForegroundWindow(_hwnd);
            uint cmd = NativeMethods.TrackPopupMenuEx(
                hMenu,
                NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_NONOTIFY | NativeMethods.TPM_RETURNCMD,
                pt.X,
                pt.Y,
                _hwnd,
                IntPtr.Zero);
            NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (cmd != 0)
            {
                _onCommand(cmd);
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(hMenu);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            var nid = new NativeMethods.NOTIFYICONDATAW
            {
                cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = TrayIconId
            };
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref nid);
        }

        if (_ownsIcon && _iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
        }

        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
