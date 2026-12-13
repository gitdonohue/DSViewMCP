using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DSViewMCP.Engine;

namespace DSViewMCP.App.Services;

/// <summary>
/// A small Shell_NotifyIcon wrapper. WinUI has no built-in tray icon; subclassing the main
/// window keeps the icon alive while the window is hidden and lets the app keep running.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 1;
    private const int WmCommand = 0x0111;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NifShowTip = 0x00000080;
    private const uint NiifInfo = 0x00000001;
    private const int NimAdd = 0x00000000;
    private const int NimDelete = 0x00000002;
    private const int NimModify = 0x00000001;
    private const int NimSetVersion = 0x00000004;
    private const int NotifyIconVersion4 = 4;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;
    private const int IdiApplication = 32512;
    private const uint TrayMenuIdBase = 0x6D00;

    private readonly IntPtr _hwnd;
    private readonly uint _id = 1;
    private readonly string _tooltip;
    private readonly IntPtr _icon;
    private IntPtr _oldWndProc;
    private readonly WndProcDelegate _wndProc;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? QuickCaptureRequested;
    public event Action? ShowDsViewRequested;
    public event Action? OpenCapturesRequested;
    public event Action? CopyConfigRequested;
    public event Action? ExitRequested;

    public TrayIcon(IntPtr hwnd, string iconPath, string tooltip, Func<bool>? isBusy = null)
    {
        _hwnd = hwnd;
        _tooltip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        _icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
        if (_icon == IntPtr.Zero)
        {
            _icon = LoadIcon(IntPtr.Zero, new IntPtr(IdiApplication));
        }

        IsBusy = isBusy ?? (() => false);
        _wndProc = WindowProc;
        _oldWndProc = SetWindowLongPtr(hwnd, -4, Marshal.GetFunctionPointerForDelegate(_wndProc));

        var data = CreateData();
        data.uFlags = NifMessage | NifIcon | NifTip | NifShowTip;
        data.hIcon = _icon;
        data.uCallbackMessage = CallbackMessage;
        data.szTip = _tooltip;

        if (!Shell_NotifyIcon(NimAdd, ref data))
        {
            DsViewMcpLog.Write("Shell_NotifyIcon(NIM_ADD) failed; no tray icon was created.");
            return;
        }

        DsViewMcpLog.Write("Tray icon created.");

        var versionData = CreateData();
        versionData.uVersion = NotifyIconVersion4;
        Shell_NotifyIcon(NimSetVersion, ref versionData);
    }

    public Func<bool> IsBusy { get; }

    public void SetTooltip(string tooltip)
    {
        var data = CreateData();
        data.uFlags = NifTip | NifShowTip;
        data.szTip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        Shell_NotifyIcon(NimModify, ref data);
    }

    public void ShowBalloon(string title, string message)
    {
        var data = CreateData();
        data.uFlags = NifInfo;
        data.szInfoTitle = title.Length > 60 ? title[..60] : title;
        data.szInfo = message.Length > 250 ? message[..250] : message;
        data.dwInfoFlags = NiifInfo;
        Shell_NotifyIcon(NimModify, ref data);
    }

    private NotifyIconData CreateData()
    {
        return new NotifyIconData
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = _id,
            szTip = "",
            szInfo = "",
            szInfoTitle = "",
        };
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == CallbackMessage)
            {
                var mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
                if (mouseMessage is WmLButtonUp)
                {
                    OpenRequested?.Invoke();
                    return IntPtr.Zero;
                }

                if (mouseMessage is WmRButtonUp or WmContextMenu)
                {
                    ShowContextMenu();
                    return IntPtr.Zero;
                }
            }

            if (msg == WmCommand)
            {
                switch (wParam.ToInt64() & 0xFFFF)
                {
                    case TrayMenuIdBase + 1:
                        OpenRequested?.Invoke();
                        return IntPtr.Zero;
                    case TrayMenuIdBase + 2:
                        QuickCaptureRequested?.Invoke();
                        return IntPtr.Zero;
                    case TrayMenuIdBase + 3:
                        ShowDsViewRequested?.Invoke();
                        return IntPtr.Zero;
                    case TrayMenuIdBase + 4:
                        OpenCapturesRequested?.Invoke();
                        return IntPtr.Zero;
                    case TrayMenuIdBase + 5:
                        CopyConfigRequested?.Invoke();
                        return IntPtr.Zero;
                    case TrayMenuIdBase + 6:
                        ExitRequested?.Invoke();
                        return IntPtr.Zero;
                }
            }
        }
        catch
        {
            // Tray callbacks must never take down the window procedure.
        }

        return CallWindowProc(_oldWndProc, hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AppendMenu(menu, 0x00000000, (UIntPtr)(TrayMenuIdBase + 1), "Open DSView MCP");
            SetMenuDefaultItem(menu, TrayMenuIdBase + 1, 0);
            AppendMenu(menu, IsBusy() ? 0x00000003u : 0x00000000u, (UIntPtr)(TrayMenuIdBase + 2), "Capture now");
            AppendMenu(menu, 0x00000800, UIntPtr.Zero, null);
            AppendMenu(menu, 0x00000000, (UIntPtr)(TrayMenuIdBase + 3), "Show DSView");
            AppendMenu(menu, 0x00000000, (UIntPtr)(TrayMenuIdBase + 4), "Open captures folder");
            AppendMenu(menu, 0x00000000, (UIntPtr)(TrayMenuIdBase + 5), "Copy MCP config");
            AppendMenu(menu, 0x00000800, UIntPtr.Zero, null);
            AppendMenu(menu, 0x00000000, (UIntPtr)(TrayMenuIdBase + 6), "Exit");

            GetCursorPos(out var point);
            SetForegroundWindow(_hwnd);
            TrackPopupMenuEx(menu, 0x0002 | 0x0004 | 0x0100, point.X, point.Y, _hwnd, IntPtr.Zero);
            PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var data = CreateData();
        Shell_NotifyIcon(NimDelete, ref data);
        if (_oldWndProc != IntPtr.Zero)
        {
            SetWindowLongPtr(_hwnd, -4, _oldWndProc);
        }

        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hinst, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr iconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }
}




