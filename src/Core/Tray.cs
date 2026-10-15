using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TrueAxis.Core;

/// <summary>The notification area icon, straight on Shell_NotifyIcon so no WinForms is loaded.</summary>
public sealed class Tray : IDisposable
{
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    const int CallbackMessage = 0x8000 + 41; // WM_APP + 41
    const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_LBUTTONDBLCLK = 0x0203;
    static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    readonly HwndSource _source;
    readonly IntPtr _icon;
    bool _added;
    string _tip = "TrueAxis";

    public event Action? Open;
    public event Action? Menu;

    public Tray(HwndSource source)
    {
        _source = source;
        ExtractIconExW(Paths.Self, 0, IntPtr.Zero, out _icon, 1);
        _source.AddHook(Hook);
    }

    public bool Visible
    {
        get => _added;
        set
        {
            if (value == _added) return;
            var data = Data();
            if (value) _added = Shell_NotifyIconW(NIM_ADD, ref data);
            else
            {
                Shell_NotifyIconW(NIM_DELETE, ref data);
                _added = false;
            }
        }
    }

    public void SetTip(string tip)
    {
        _tip = tip.Length > 127 ? tip.Substring(0, 127) : tip;
        if (!_added) return;
        var data = Data();
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    NOTIFYICONDATAW Data() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _source.Handle,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
    };

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            switch ((int)lParam & 0xffff)
            {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                    Open?.Invoke();
                    break;
                case WM_RBUTTONUP:
                    SetForegroundWindow(hwnd);
                    Menu?.Invoke();
                    break;
            }
            handled = true;
        }
        else if (msg == TaskbarCreated && _added)
        {
            // Explorer restarted: put the icon back
            _added = false;
            Visible = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Visible = false;
        _source.RemoveHook(Hook);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATAW data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
}
