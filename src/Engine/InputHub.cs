using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>An opened physical controller. The input thread fills the arrays; readers copy them under the lock.</summary>
public sealed class Joy
{
    internal IntPtr Handle;
    internal int Refs;
    readonly object _gate = new();
    double[] _axes = Array.Empty<double>();
    bool[] _buttons = Array.Empty<bool>();
    bool _paused;
    InversionToggle[] _toggles = Array.Empty<InversionToggle>();

    internal void SetToggles(InversionToggle[] toggles)
    {
        lock (_gate)
        {
            if (_toggles == toggles) return;
            _toggles = toggles;
            foreach (var t in toggles)
                t.Down = !_paused && t.Button < _buttons.Length ? _buttons[t.Button] != t.Closed : null;
        }
    }

    void UpdateToggles()
    {
        foreach (var t in _toggles)
        {
            if (_paused || t.Button >= _buttons.Length)
            {
                t.Down = null;
                continue;
            }
            var down = _buttons[t.Button] != t.Closed;
            if (down && t.Down == false) t.Flipped = !t.Flipped;
            t.Down = down;
        }
    }

    public int DeviceIndex { get; internal set; }
    public int InstanceId { get; internal set; }
    public string Name { get; internal set; } = "";
    public int NumAxes { get; internal set; }
    public int NumButtons { get; internal set; }
    public int NumHats { get; internal set; }
    public bool Attached { get; internal set; } = true;
    /// <summary>The mouse and keyboard, filled by <see cref="MouseInput"/> instead of SDL.</summary>
    public bool Virtual { get; internal set; }

    /// <summary>Axis values 0..1 (rest 0.5) and button states, as 4.x read them.</summary>
    public void Snapshot(ref double[] axes, ref bool[] buttons, MapConfig? config = null)
    {
        lock (_gate)
        {
            if (!Attached)
            {
                axes = Array.Empty<double>();
                buttons = Array.Empty<bool>();
                return;
            }
            if (axes.Length != _axes.Length) axes = new double[_axes.Length];
            if (buttons.Length != _buttons.Length) buttons = new bool[_buttons.Length];
            Array.Copy(_axes, axes, _axes.Length);
            Array.Copy(_buttons, buttons, _buttons.Length);
            if (!_paused) config?.ApplyButtonInversion(buttons);
        }
    }

    public (double[] Axes, bool[] Buttons) Snapshot(MapConfig? config = null)
    {
        double[] a = Array.Empty<double>();
        bool[] b = Array.Empty<bool>();
        Snapshot(ref a, ref b, config);
        return (a, b);
    }

    internal void Read()
    {
        var h = Handle;
        lock (_gate)
        {
            if (_axes.Length != NumAxes) _axes = new double[NumAxes];
            if (_buttons.Length != NumButtons) _buttons = new bool[NumButtons];
            for (var i = 0; i < _axes.Length; i++) _axes[i] = (Sdl.SDL_JoystickGetAxis(h, i) / 32768.0 + 1) / 2;
            for (var i = 0; i < _buttons.Length; i++) _buttons[i] = Sdl.SDL_JoystickGetButton(h, i) != 0;
            UpdateToggles();
        }
    }

    internal void ReadMouse()
    {
        lock (_gate)
        {
            if (_axes.Length != NumAxes) _axes = new double[NumAxes];
            if (_buttons.Length != NumButtons) _buttons = new bool[NumButtons];
            _paused = !MouseInput.Instance.Read(_axes, _buttons);
            UpdateToggles();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _axes = Array.Empty<double>();
            _buttons = Array.Empty<bool>();
            foreach (var t in _toggles) t.Flipped = false;
            _toggles = Array.Empty<InversionToggle>();
        }
    }
}

/// <summary>
/// Owns SDL on one thread. Each tick it updates every opened controller and then runs the output step, so a wheel
/// movement reaches the virtual controller within one tick. While emulating, a tick is 1 ms on a high-resolution timer;
/// otherwise it slows down, and almost stops while the window is hidden.
/// </summary>
public sealed class InputHub
{
    public static InputHub Instance { get; } = new();

    readonly ConcurrentQueue<Action> _work = new();
    readonly Dictionary<int, Joy> _open = new();
    readonly List<Joy> _list = new();
    Thread? _thread;
    IntPtr _timer;
    readonly AutoResetEvent _wake = new(false);
    IntPtr[] _handles = Array.Empty<IntPtr>();
    int _lastCount = -1;
    volatile bool _stop;

    /// <summary>Runs on the input thread after every controller has been read.</summary>
    public Action? Tick;
    /// <summary>The controller list changed (plugged in or removed). Raised on the input thread.</summary>
    public event Action? DevicesChanged;
    /// <summary>An opened controller went away. Raised on the input thread.</summary>
    public event Action<Joy>? Detached;

    /// <summary>Fast ticks while emulating or recording.</summary>
    public volatile bool Active;
    /// <summary>Medium ticks while the window shows live values.</summary>
    public volatile bool Visible = true;
    public bool Ready { get; private set; }
    public string Error { get; private set; } = "";

    public void Start()
    {
        if (_thread != null) return;
        var started = new ManualResetEventSlim();
        _thread = new Thread(() => Run(started)) { IsBackground = true, Name = "TrueAxis input", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        started.Wait(5000);
    }

    public void Stop()
    {
        _stop = true;
        _thread?.Join(1500);
    }

    /// <summary>Run work on the input thread and wait for its result.</summary>
    public T Invoke<T>(Func<T> f)
    {
        if (Thread.CurrentThread == _thread) return f();
        using var done = new ManualResetEventSlim();
        T result = default!;
        Exception? error = null;
        _work.Enqueue(() =>
        {
            try { result = f(); }
            catch (Exception e) { error = e; }
            finally { done.Set(); }
        });
        Wake();
        if (!done.Wait(10000)) throw new TimeoutException("The input thread did not answer");
        if (error != null) throw error;
        return result;
    }

    public void Invoke(Action a) => Invoke(() => { a(); return 0; });

    // ---- SDL operations (input thread) ----

    /// <summary>"Name (ID: n)" for every controller, the list format 4.x saved.</summary>
    public List<string> Enumerate(bool rescan) => Invoke(() =>
    {
        if (rescan && _open.Count == 0)
        {
            // Same as pygame.joystick.quit()/init(): a fresh scan of the drivers
            Sdl.SDL_QuitSubSystem(Sdl.INIT_JOYSTICK);
            Sdl.SDL_InitSubSystem(Sdl.INIT_JOYSTICK);
            Sdl.SDL_JoystickEventState(0);
        }
        Sdl.SDL_JoystickUpdate();
        var n = Sdl.SDL_NumJoysticks();
        _lastCount = n;
        var names = new List<string>();
        for (var i = 0; i < n; i++)
        {
            var name = Sdl.NameForIndex(i);
            names.Add(name.Length > 0 ? $"{name} (ID: {i})" : $"Device {i} (Error)");
        }
        // Last, so saved indices of real controllers keep pointing at them
        names.Add(MouseInput.DeviceName);
        return names;
    });

    public Joy? Open(int deviceIndex) => Invoke(() =>
    {
        if (deviceIndex < 0 || deviceIndex >= Sdl.SDL_NumJoysticks()) return null;
        var id = Sdl.SDL_JoystickGetDeviceInstanceID(deviceIndex);
        if (_open.TryGetValue(id, out var existing))
        {
            existing.Refs++;
            return existing;
        }
        var h = Sdl.SDL_JoystickOpen(deviceIndex);
        if (h == IntPtr.Zero) throw new InvalidOperationException(Sdl.Error);
        var joy = new Joy
        {
            Handle = h,
            Refs = 1,
            DeviceIndex = deviceIndex,
            InstanceId = Sdl.SDL_JoystickInstanceID(h),
            Name = Sdl.Name(h),
            NumAxes = Math.Max(0, Sdl.SDL_JoystickNumAxes(h)),
            NumButtons = Math.Max(0, Sdl.SDL_JoystickNumButtons(h)),
            NumHats = Math.Max(0, Sdl.SDL_JoystickNumHats(h)),
        };
        joy.Read();
        _open[joy.InstanceId] = joy;
        _list.Add(joy);
        return joy;
    });

    /// <summary>The mouse and keyboard as a controller. Hooks run only while it is open.</summary>
    public Joy OpenMouse() => Invoke(() =>
    {
        if (_open.TryGetValue(MouseId, out var existing))
        {
            existing.Refs++;
            return existing;
        }
        MouseInput.Instance.Nudge = Wake;
        MouseInput.Instance.Open();
        var joy = new Joy
        {
            Refs = 1,
            DeviceIndex = -1,
            InstanceId = MouseId,
            Name = MouseInput.DeviceName,
            NumAxes = MouseInput.AxisCount,
            NumButtons = MouseInput.ButtonCount,
            Virtual = true,
        };
        joy.ReadMouse();
        _open[MouseId] = joy;
        _list.Add(joy);
        return joy;
    });

    const int MouseId = -2;

    public void Close(Joy? joy)
    {
        if (joy == null) return;
        Invoke(() =>
        {
            if (--joy.Refs > 0) return;
            if (joy.Virtual) MouseInput.Instance.Close();
            _open.Remove(joy.InstanceId);
            _list.Remove(joy);
            if (joy.Handle != IntPtr.Zero) Sdl.SDL_JoystickClose(joy.Handle);
            joy.Handle = IntPtr.Zero;
            joy.Attached = false;
            joy.Clear();
        });
    }

    /// <summary>Name, axes, buttons and hats of every controller, for telemetry and the hardware report.</summary>
    public List<JObj> Inventory() => Invoke(() =>
    {
        var list = new List<JObj>();
        var n = Math.Min(Sdl.SDL_NumJoysticks(), 12);
        for (var i = 0; i < n; i++)
        {
            var id = Sdl.SDL_JoystickGetDeviceInstanceID(i);
            IntPtr h;
            var opened = false;
            if (_open.TryGetValue(id, out var joy)) h = joy.Handle;
            else if (Active)
            {
                // Opening a device can take a while; never stall live output for a report
                list.Add(new JObj { ["index"] = (long)i, ["name"] = Sdl.NameForIndex(i) });
                continue;
            }
            else
            {
                h = Sdl.SDL_JoystickOpen(i);
                opened = true;
            }
            if (h == IntPtr.Zero)
            {
                list.Add(new JObj { ["index"] = (long)i, ["name"] = "Unknown device", ["error"] = Sdl.Error });
                continue;
            }
            list.Add(new JObj
            {
                ["index"] = (long)i,
                ["name"] = Sdl.Name(h),
                ["axes"] = (long)Sdl.SDL_JoystickNumAxes(h),
                ["buttons"] = (long)Sdl.SDL_JoystickNumButtons(h),
                ["hats"] = (long)Sdl.SDL_JoystickNumHats(h),
            });
            if (opened) Sdl.SDL_JoystickClose(h);
        }
        return list;
    });

    // ---- thread ----

    void Run(ManualResetEventSlim started)
    {
        try
        {
            var dll = Paths.Unpack("sdl-2.28.4", "SDL2.dll");
            if (!Paths.Load(dll)) throw new DllNotFoundException("SDL2.dll could not be loaded");
            Sdl.SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
            if (Sdl.SDL_Init(Sdl.INIT_JOYSTICK) != 0) throw new InvalidOperationException(Sdl.Error);
            // Values are read straight from the joysticks, so SDL does not need to queue an event per axis change
            Sdl.SDL_JoystickEventState(0);
            Ready = true;
        }
        catch (Exception e)
        {
            Error = e.Message;
            Log.Write("[INPUT] " + e);
        }
        finally
        {
            started.Set();
        }

        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION (Windows 10 1803+): 1 ms waits without raising the system timer rate
        _timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2, 0x1F0003);
        if (_timer == IntPtr.Zero) _timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0, 0x1F0003);

        var lastScan = Environment.TickCount;
        while (!_stop)
        {
            while (_work.TryDequeue(out var job)) job();
            if (Ready)
            {
                try { Step(ref lastScan); }
                catch (Exception e) { Log.Write("[INPUT] " + e.Message); }
            }
            Wait(Active ? 1 : Visible ? 4 : 100);
        }
        if (Ready)
        {
            foreach (var j in _list) Sdl.SDL_JoystickClose(j.Handle);
            Sdl.SDL_Quit();
        }
    }

    void Step(ref int lastScan)
    {
        PumpMessages();
        Sdl.SDL_JoystickUpdate();
        for (var i = _list.Count - 1; i >= 0; i--)
        {
            var j = _list[i];
            if (j.Virtual)
            {
                j.ReadMouse();
                continue;
            }
            if (Sdl.SDL_JoystickGetAttached(j.Handle) == 0)
            {
                j.Attached = false;
                j.Clear();
                _list.RemoveAt(i);
                _open.Remove(j.InstanceId);
                Sdl.SDL_JoystickClose(j.Handle);
                j.Handle = IntPtr.Zero;
                Detached?.Invoke(j);
                continue;
            }
            j.Read();
        }
        Tick?.Invoke();

        // Plugging a controller in or out changes the count; look twice a second
        var now = Environment.TickCount;
        if (now - lastScan >= 500)
        {
            lastScan = now;
            var n = Sdl.SDL_NumJoysticks();
            if (_lastCount >= 0 && n != _lastCount) DevicesChanged?.Invoke();
            _lastCount = n;
        }
    }

    void Wait(int ms)
    {
        if (_timer != IntPtr.Zero)
        {
            long due = -ms * 10_000L;
            if (SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                if (_handles.Length == 0) _handles = new[] { _timer, _wake.SafeWaitHandle.DangerousGetHandle() };
                // Raw input for SDL's helper window also ends the wait, so those controllers are read on arrival
                MsgWaitForMultipleObjects(2, _handles, false, (uint)(ms + 50), QS_RAWINPUT);
                return;
            }
        }
        _wake.WaitOne(ms);
    }

    /// <summary>Cut the current wait short so queued work runs now.</summary>
    void Wake() => _wake.Set();

    static void PumpMessages()
    {
        while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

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

    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWaitableTimerExW(IntPtr attrs, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr arg, bool resume);
    const uint QS_RAWINPUT = 0x0400;
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint count, IntPtr[] handles, bool all, uint ms, uint wakeMask);
}
