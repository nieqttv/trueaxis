using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>How the mouse steers. Replaced as a whole, so the threads never see half a change.</summary>
public sealed class MouseSettings
{
    /// <summary>Steer from where the mouse is instead of how fast it moves.</summary>
    public bool Position;
    public double Sensitivity = 1.0;
    /// <summary>Velocity is averaged over this window, as rlm2c's sample_window.</summary>
    public int WindowMs = 20;
    public bool LockCursor = true;
    public bool BlockBound = true;

    public static MouseSettings FromJson(JObj? o)
    {
        var s = new MouseSettings();
        if (o == null) return s;
        s.Position = o.Str("steering", "velocity") == "position";
        s.Sensitivity = Math.Max(0.05, Math.Min(10, o.Num("sensitivity", 1.0)));
        s.WindowMs = Math.Max(4, Math.Min(200, o.Int("window_ms", 20)));
        s.LockCursor = o.Bool("lock_cursor", true);
        s.BlockBound = o.Bool("block_bound", true);
        return s;
    }

    public JObj ToJson() => new()
    {
        ["steering"] = Position ? "position" : "velocity",
        ["sensitivity"] = Sensitivity,
        ["window_ms"] = (long)WindowMs,
        ["lock_cursor"] = LockCursor,
        ["block_bound"] = BlockBound,
    };

    public MouseSettings Clone() => (MouseSettings)MemberwiseClone();
}

/// <summary>
/// The mouse and keyboard as one controller, the way bozbez's rlm2c drives Trackmania: steering from mouse movement
/// (its speed over a short window, or its position) and every mouse button and key as a controller button. Movement
/// comes from raw input, so it keeps counting when the cursor sits at a screen edge; buttons and keys come from
/// low-level hooks, which can also keep bound inputs away from other apps while emulating. It all runs on one thread
/// with its own message loop, and only while the device is open.
/// </summary>
public sealed class MouseInput
{
    public const string DeviceName = "Mouse & keyboard";
    /// <summary>Buttons 0-4 are the mouse buttons; a key is KeyBase + its virtual-key code.</summary>
    public const int KeyBase = 8;
    public const int ButtonCount = KeyBase + 256;
    public const int AxisCount = 2;

    /// <summary>Counts per second for full lock at sensitivity 1, as in rlm2c.</summary>
    const double VelocityRange = 10000;
    /// <summary>Counts from center to full lock at sensitivity 1.</summary>
    const double PositionRange = 3000;

    public static MouseInput Instance { get; } = new();

    readonly object _gate = new();
    readonly bool[] _buttons = new bool[ButtonCount];
    readonly bool[] _blocked = new bool[ButtonCount];
    readonly long[] _pressedAt = new long[ButtonCount];
    readonly long[] _sampleTime = new long[8192];
    readonly int[] _sampleX = new int[8192], _sampleY = new int[8192];
    int _head, _count;
    double _posX, _posY;
    int _lastAbsX = int.MinValue, _lastAbsY;

    Thread? _thread;
    uint _threadId;
    int _refs;
    IntPtr _hwnd, _mouseHook, _keyHook, _raw;
    bool _clipped;
    readonly HookProc _mouseProc, _keyProc;
    readonly int _pid = Process.GetCurrentProcess().Id;

    public volatile MouseSettings Settings = new();
    /// <summary>Inputs with a mapping; only these are kept from other apps.</summary>
    public volatile bool[] Bound = new bool[ButtonCount];
    internal volatile MapConfig? ButtonConfig;
    public volatile int[] PauseButtons = Array.Empty<int>();
    public volatile int[] CenterButtons = Array.Empty<int>();
    /// <summary>A button or key changed; the input thread should read now.</summary>
    public Action? Nudge;
    /// <summary>Paused or resumed with the pause binding. Raised on the mouse thread.</summary>
    public event Action<bool>? PausedChanged;

    volatile bool _emulating, _paused;
    public bool Paused => _paused;

    MouseInput()
    {
        _mouseProc = MouseHook;
        _keyProc = KeyHook;
    }

    /// <summary>Emulation started or stopped. Starting always resumes and recenters.</summary>
    public void SetEmulating(bool on)
    {
        _emulating = on;
        _paused = false;
        Center();
    }

    public void Center()
    {
        lock (_gate)
        {
            _posX = _posY = 0;
            _count = 0;
        }
    }

    // ---- lifetime ----

    public void Open()
    {
        if (Interlocked.Increment(ref _refs) > 1) return;
        using var started = new ManualResetEventSlim();
        _thread = new Thread(() => Run(started)) { IsBackground = true, Name = "TrueAxis mouse", Priority = ThreadPriority.Highest };
        _thread.Start();
        started.Wait(3000);
    }

    public void Close()
    {
        if (Interlocked.Decrement(ref _refs) > 0) return;
        var t = _thread;
        _thread = null;
        if (t == null) return;
        PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        t.Join(1000);
        lock (_gate) Array.Clear(_buttons, 0, _buttons.Length);
        Center();
    }

    void Run(ManualResetEventSlim started)
    {
        _threadId = GetCurrentThreadId();
        try
        {
            var module = GetModuleHandleW(null);
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                hInstance = module,
                lpszClassName = "TrueAxisMouse",
            };
            RegisterClassExW(ref wc);
            _hwnd = CreateWindowExW(0, "TrueAxisMouse", "", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, module, IntPtr.Zero);
            var device = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd };
            if (!RegisterRawInputDevices(new[] { device }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                Log.Write("[MOUSE] raw input: " + Marshal.GetLastWin32Error());
            _raw = Marshal.AllocHGlobal(256);
            _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, module, 0);
            _keyHook = SetWindowsHookExW(WH_KEYBOARD_LL, _keyProc, module, 0);
            SetTimer(_hwnd, (IntPtr)1, 50, IntPtr.Zero);
        }
        catch (Exception e)
        {
            Log.Write("[MOUSE] " + e);
        }
        finally
        {
            started.Set();
        }

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_INPUT) ReadRaw(msg.lParam);
            else if (msg.message == WM_TIMER)
            {
                UpdateClip();
                Reconcile();
            }
            DispatchMessageW(ref msg);
        }

        Unclip();
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
        _mouseHook = _keyHook = IntPtr.Zero;
        var off = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = RIDEV_REMOVE };
        RegisterRawInputDevices(new[] { off }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        if (_raw != IntPtr.Zero) Marshal.FreeHGlobal(_raw);
        _raw = IntPtr.Zero;
    }

    // ---- movement ----

    void ReadRaw(IntPtr handle)
    {
        uint size = 256;
        var header = (uint)(8 + IntPtr.Size * 2);
        if (GetRawInputData(handle, RID_INPUT, _raw, ref size, header) == unchecked((uint)-1)) return;
        if (Marshal.ReadInt32(_raw) != RIM_TYPEMOUSE) return;
        var at = (int)header;
        var flags = Marshal.ReadInt16(_raw, at);
        var x = Marshal.ReadInt32(_raw, at + 12);
        var y = Marshal.ReadInt32(_raw, at + 16);
        if ((flags & MOUSE_MOVE_ABSOLUTE) != 0)
        {
            // Tablets and remote desktop report positions; steer from the change
            if (_lastAbsX == int.MinValue)
            {
                _lastAbsX = x;
                _lastAbsY = y;
                return;
            }
            (x, _lastAbsX) = (x - _lastAbsX, x);
            (y, _lastAbsY) = (y - _lastAbsY, y);
            // 0..65535 spans the screen; bring it near mouse counts
            x /= 32;
            y /= 32;
        }
        if (x == 0 && y == 0) return;
        var s = Settings;
        lock (_gate)
        {
            var i = (_head + _count) % _sampleTime.Length;
            if (_count == _sampleTime.Length) _head = (_head + 1) % _sampleTime.Length;
            else _count++;
            _sampleTime[i] = Stopwatch.GetTimestamp();
            _sampleX[i] = x;
            _sampleY[i] = y;
            var range = PositionRange;
            _posX = Math.Max(-range, Math.Min(range, _posX + x * s.Sensitivity));
            _posY = Math.Max(-range, Math.Min(range, _posY + y * s.Sensitivity));
        }
    }

    /// <summary>Steer and the second axis (0..1, rest 0.5) and every button. Input thread, every tick.</summary>
    internal bool Read(double[] axes, bool[] buttons)
    {
        var s = Settings;
        double x, y;
        bool paused;
        lock (_gate)
        {
            paused = _emulating && _paused;
            if (paused)
            {
                x = y = 0;
                Array.Clear(buttons, 0, buttons.Length);
            }
            else
            {
                if (s.Position)
                {
                    x = _posX / PositionRange;
                    y = _posY / PositionRange;
                }
                else
                {
                    var window = s.WindowMs / 1000.0;
                    var oldest = Stopwatch.GetTimestamp() - (long)(window * Stopwatch.Frequency);
                    long sx = 0, sy = 0;
                    var kept = 0;
                    for (var k = _count - 1; k >= 0; k--)
                    {
                        var i = (_head + k) % _sampleTime.Length;
                        if (_sampleTime[i] < oldest) break;
                        sx += _sampleX[i];
                        sy += _sampleY[i];
                        kept++;
                    }
                    // Older samples can never count again
                    _head = (_head + _count - kept) % _sampleTime.Length;
                    _count = kept;
                    var scale = s.Sensitivity / (VelocityRange * window);
                    x = sx * scale;
                    y = sy * scale;
                }
                Array.Copy(_buttons, buttons, Math.Min(_buttons.Length, buttons.Length));
            }
        }
        axes[0] = (Math.Max(-1, Math.Min(1, x)) + 1) / 2;
        // Pushing the mouse away raises the second axis
        if (axes.Length > 1) axes[1] = (Math.Max(-1, Math.Min(1, -y)) + 1) / 2;
        return !paused;
    }

    // ---- buttons and keys ----

    IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var msg = (int)wParam;
            int index;
            bool down;
            switch (msg)
            {
                case 0x201: index = 0; down = true; break;
                case 0x202: index = 0; down = false; break;
                case 0x204: index = 1; down = true; break;
                case 0x205: index = 1; down = false; break;
                case 0x207: index = 2; down = true; break;
                case 0x208: index = 2; down = false; break;
                case 0x20B:
                case 0x20C:
                    index = (Marshal.ReadInt32(lParam, 8) >> 16) == 2 ? 4 : 3;
                    down = msg == 0x20B;
                    break;
                default: index = -1; down = false; break;
            }
            if (index >= 0 && Handle(index, down)) return (IntPtr)1;
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    IntPtr KeyHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var vk = Marshal.ReadInt32(lParam) & 0xff;
            var flags = Marshal.ReadInt32(lParam, 8);
            // Keys TrueAxis sends itself (mapped key outputs, macros) are not input
            if ((flags & LLKHF_INJECTED) == 0)
            {
                var msg = (int)wParam;
                var down = msg is 0x100 or 0x104;
                if ((down || msg is 0x101 or 0x105) && Handle(KeyBase + vk, down)) return (IntPtr)1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Record a change and say whether to keep it from other apps. A release is kept back exactly when its press was.</summary>
    bool Handle(int index, bool down)
    {
        bool changed;
        lock (_gate)
        {
            changed = _buttons[index] != down;
            _buttons[index] = down;
            if (changed && down) _pressedAt[index] = Environment.TickCount;
        }
        var pause = Array.IndexOf(PauseButtons, index) >= 0;
        if (changed && _emulating && down != (ButtonConfig?.IsInverted(index) == true))
        {
            if (pause)
            {
                _paused = !_paused;
                Center();
                PausedChanged?.Invoke(_paused);
            }
            else if (Array.IndexOf(CenterButtons, index) >= 0) Center();
        }
        if (changed) Nudge?.Invoke();

        if (!down)
        {
            var was = _blocked[index];
            _blocked[index] = false;
            return was;
        }
        if (!changed) return _blocked[index]; // auto-repeat follows the first press
        var block = _emulating && Settings.BlockBound && (pause || (!_paused && Bound[index])) && !OwnWindowInFront();
        _blocked[index] = block;
        return block;
    }

    /// <summary>
    /// Hooks never see a release that happens on another desktop (lock screen, UAC), which would leave an input held.
    /// Inputs that were not kept from the system are checked against its own key state. Kept ones can not be: the
    /// system never saw them go down.
    /// </summary>
    void Reconcile()
    {
        var now = Environment.TickCount;
        var released = false;
        // Keys only: mouse buttons come back with the next click, and their key state depends on button swapping
        for (var i = KeyBase; i < ButtonCount; i++)
        {
            if (!_buttons[i] || _blocked[i] || now - _pressedAt[i] < 250) continue;
            if ((GetAsyncKeyState(i - KeyBase) & 0x8000) != 0) continue;
            lock (_gate) _buttons[i] = false;
            released = true;
        }
        if (released) Nudge?.Invoke();
    }

    bool OwnWindowInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == _pid;
    }

    // ---- cursor lock ----

    RECT _clip;

    /// <summary>Hold the cursor still while emulating. Windows drops a clip on focus changes, so it is renewed.</summary>
    void UpdateClip()
    {
        var want = _emulating && !_paused && Settings.LockCursor && !OwnWindowInFront();
        if (!want)
        {
            Unclip();
            return;
        }
        if (!_clipped)
        {
            GetCursorPos(out var p);
            _clip = new RECT { Left = p.X, Top = p.Y, Right = p.X + 1, Bottom = p.Y + 1 };
            _clipped = true;
        }
        ClipCursor(ref _clip);
    }

    void Unclip()
    {
        if (!_clipped) return;
        _clipped = false;
        ClipCursor(IntPtr.Zero);
    }

    // ---- names ----

    static readonly string[] MouseNames = { "Left click", "Right click", "Middle click", "Mouse back", "Mouse forward" };

    /// <summary>"Left click", "Space", "W": the input behind a button index.</summary>
    public static string Name(int index)
    {
        if (index >= 0 && index < MouseNames.Length) return MouseNames[index];
        var vk = index - KeyBase;
        if (vk < 1 || vk > 255) return "Input " + index;
        // Punctuation keys read best as the character they type: "` key" rather than "Grave"
        if (vk is >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDF or 0xE2)
        {
            var ch = (char)(MapVirtualKeyW((uint)vk, 2) & 0xffff);
            if (ch > ' ') return ch + " key";
        }
        var scan = MapVirtualKeyW((uint)vk, 0);
        var extended = vk is >= 0x21 and <= 0x2E or 0xA3 or 0xA5 or 0x5B or 0x5C or 0x6F or 0x90;
        var lp = (int)(scan << 16) | (extended ? 1 << 24 : 0);
        var buffer = new char[64];
        var n = GetKeyNameTextW(lp, buffer, buffer.Length);
        var name = n > 0 ? new string(buffer, 0, n) : $"Key {vk:X2}";
        if (vk is 0xA0 or 0xA2 or 0xA4) name = "Left " + name.Replace("Left ", "");
        else if (vk is 0xA1 or 0xA3 or 0xA5) name = "Right " + name.Replace("Right ", "");
        return name.Length > 1 ? char.ToUpper(name[0]) + name.Substring(1).ToLowerInvariant() : name;
    }

    /// <summary>The mouse buttons, then every key that is mapped, in index order.</summary>
    public static List<int> Listed(IEnumerable<int> mapped)
    {
        var set = new SortedSet<int> { 0, 1, 2, 3, 4 };
        foreach (var i in mapped)
            if (i >= 0 && i < ButtonCount) set.Add(i);
        return new List<int>(set);
    }

    // ---- interop ----

    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    const uint WM_QUIT = 0x12, WM_TIMER = 0x113, WM_INPUT = 0xFF;
    const uint RID_INPUT = 0x10000003;
    const int RIM_TYPEMOUSE = 0;
    const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1;
    const short MOUSE_MOVE_ABSOLUTE = 1;
    const int LLKHF_INJECTED = 0x10;
    static readonly IntPtr HWND_MESSAGE = new(-3);

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE
    {
        public ushort usUsagePage, usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr raw, uint command, IntPtr data, ref uint size, uint header);
    [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool ClipCursor(ref RECT rect);
    [DllImport("user32.dll")] static extern bool ClipCursor(IntPtr rect);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameTextW(int lParam, char[] buffer, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
}
