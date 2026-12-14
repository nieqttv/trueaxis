using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Threading;
using TrueAxis.Core;

namespace TrueAxis.Engine;

public enum Tone { Muted, Success, Warning, Error }

/// <summary>
/// The application state and every operation the window offers, ported from TrueAxisBackend in 4.8. State lives on
/// the UI thread; the input thread only reads the frozen <see cref="MapConfig"/> published by <see cref="Publish"/>.
/// </summary>
public sealed partial class Backend : INotifyPropertyChanged
{
    public static Backend Instance { get; private set; } = null!;
    public static string CurrentVersion => typeof(Backend).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "5.0.0";

    public event PropertyChangedEventHandler? PropertyChanged;
#if !COMP
    /// <summary>The macro list or its triggers changed.</summary>
    public event Action? MacrosChanged;
#endif
    /// <summary>Button mappings were replaced (device switch, import, auto-configure).</summary>
    public event Action? ButtonMappingsChanged;
    /// <summary>Slots were added, removed or changed.</summary>
    public event Action? SlotsChanged;
    /// <summary>The ViGEm driver is missing and the user should be offered the install.</summary>
    public event Action? VigemMissing;

    readonly Dispatcher _ui;

    // ---- state (UI thread) ----
    List<string> _devices = new() { "Scanning devices..." };
    int _currentDeviceIndex;
    string _currentProfile = Profiles.Default;
    string _profileSource = "default";
    bool _invertGas, _invertBrake;
    Dictionary<string, PedalCal> _pedalCal = new();
    Dictionary<string, Dictionary<string, PedalCal>> _userPedalCals = new();
    int _steeringAxis = -1;
    Dictionary<string, int> _userSteeringAxes = new();
    bool _square;
    double _squareArea = 0.5;
    bool _deadzoneEnabled;
    double _deadzone;
    string _curve = "linear";
    List<CurvePoint>? _curvePoints;
    MouseSettings _mouse = new();
    int _steeringRange = 900;
    double _centerSpring;
    double _centerSpringWidth = 0.05;
    double _rampWidth = 5.0;
#if !COMP
    int _neutralButton = -1;
    int _actionButton = -1;
    int _actionMax;
    string _actionMode = "hold";
#endif
    string _themeMode = "";
    bool _autoStart, _startMinimized, _hideToTray;
    bool _initializing = true;
    bool _loadingButtonMappings;
    Dictionary<string, string> _buttonMapping = new();
    Dictionary<string, string> _userProfileOverrides = new();
    Dictionary<string, Dictionary<string, string>> _userButtonOverrides = new();
    Dictionary<string, bool> _userConfiguredDevices = new();
    List<DeviceSlot> _slots = new() { new DeviceSlot(0) };
    int _activeSlot;
    Joy? _joy;
    Joy? _pedalJoy;
    string _statusText = "Ready";
    Tone _statusTone = Tone.Muted;
    bool _running;
    DateTime? _sessionStart;
    string _sessionTime = "";
    string? _reconnectName;

    public bool LaunchedFromStartup { get; set; }

    // ---- timers ----
    readonly DispatcherTimer _saveTimer, _hardwareApplyTimer, _statusRevert, _sessionTimer;

    public Backend(Dispatcher ui)
    {
        Instance = this;
        _ui = ui;
        _saveTimer = Timer(250, () => SaveSettings(force: true));
        _hardwareApplyTimer = Timer(150, () => ReassertHardware(showStatus: true));
        _statusRevert = Timer(3000, RevertStatus);
        _sessionTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
        _sessionTimer.Tick += (_, _) => UpdateSessionTime();
        _hardware = new HardwareWorker(r => _ui.BeginInvoke(new Action(() => HardwareFinished(r))));
        _ui.ShutdownStarted += (_, _) => _trackmaniaLights.Stop();
    }

    DispatcherTimer Timer(int ms, Action action)
    {
        var t = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            action();
        };
        return t;
    }

    static void Restart(DispatcherTimer t)
    {
        t.Stop();
        t.Start();
    }

    /// <summary>Load everything and start the input thread. The first scan runs after the window has painted.</summary>
    public void Start()
    {
        SyncHiding();
        Paths.MigrateLegacy();
        _installId = InstallId();
        LoadButtonMapping();
        LoadSettings();
#if !COMP
        LoadMacros();
#endif

        var hub = InputHub.Instance;
        hub.Tick = EngineTick;
        hub.DevicesChanged += () => _ui.BeginInvoke(new Action(OnDevicesChanged));
        hub.Detached += j => _ui.BeginInvoke(new Action(() => OnDetached(j)));
        hub.Start();
        if (!hub.Ready) Status("Controller input unavailable: " + hub.Error, Tone.Error);

        After(100, RefreshDevices);
        After(900, RestoreDeviceSelection);
        After(1000, () => _initializing = false);
        After(1000, UpdateVigemStatus);
        After(1100, TryAutoStartEmulation);
        After(1500, () => Reassert(pulse: true));
        After(_autoStart ? 1500 : 12000, ApplyAutoStart);
#if !COMP
        After(1800, ConsumeUpdateState);
        After(3000, () => CheckForUpdates(quiet: true));
        Every(TimeSpan.FromMinutes(5), () => CheckForUpdates(quiet: true));
#endif
        After(5200, SendStartupTelemetry);
        Every(TimeSpan.FromMinutes(5), SendPresenceTelemetry);
        Every(TimeSpan.FromSeconds(8), () => Reassert());
    }

    /// <summary>
    /// For --shot live: loads the real settings and reads the controllers, but never saves, never talks to the wheel
    /// hardware and never goes online.
    /// </summary>
    public static bool ReadOnly { get; private set; }

    public void StartReadOnly()
    {
        ReadOnly = true;
        LoadButtonMapping();
        LoadSettings();
#if !COMP
        LoadMacros();
#endif
        var hub = InputHub.Instance;
        hub.Start();
        After(100, RefreshDevices);
        After(400, RestoreDeviceSelection);
    }

    void After(int ms, Action a) => Timer(ms, a).Start();

    void Every(TimeSpan interval, Action a)
    {
        var t = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = interval };
        t.Tick += (_, _) => a();
        t.Start();
    }

    void Ui(Action a)
    {
        if (_ui.CheckAccess()) a();
        else _ui.BeginInvoke(a);
    }

    void Notify(params string[] names)
    {
        var h = PropertyChanged;
        if (h == null) return;
        foreach (var n in names) h(this, new PropertyChangedEventArgs(n));
    }

    // ---- status line ----

    public string StatusText => _statusText;
    public Tone StatusTone => _statusTone;

    /// <summary>Show a message in the footer. Confirmations fall back to the baseline after 3 s; warnings stay until replaced.</summary>
    public void Status(string text, Tone tone)
    {
        Ui(() =>
        {
            _statusText = text;
            _statusTone = tone;
            Notify(nameof(StatusText), nameof(StatusTone));
            if (tone is Tone.Success or Tone.Muted) Restart(_statusRevert);
            else _statusRevert.Stop();
        });
    }

    void RevertStatus()
    {
#if !COMP
        if (UpdateBusy) return;
#endif
        _statusText = _running ? "Active: Emulating controller" : "Ready";
        _statusTone = _running ? Tone.Success : Tone.Muted;
        Notify(nameof(StatusText), nameof(StatusTone));
    }

    // ---- bindable properties ----

    public bool Running => _running;
    public IReadOnlyList<string> Devices => _devices;
    public int CurrentDeviceIndex => _currentDeviceIndex;
    public string CurrentProfile => _currentProfile;
    public string ProfileDescription => Profiles.Get(_currentProfile).Desc;
    public IReadOnlyList<string> ProfileNames { get; } = Profiles.All.Select(p => p.Name).ToList();
    public bool InvertGas => _invertGas;
    public bool InvertBrake => _invertBrake;
    public bool ClutchMapped => _pedalCal.ContainsKey("clutch");
    public bool InvertClutch => _pedalCal.TryGetValue("clutch", out var c) && c.Invert;
    public bool SquareInput => _square;
    public double SquareArea => _squareArea;
    public bool DeadzoneEnabled => _deadzoneEnabled;
    public double Deadzone => _deadzone;
    public int SteeringRange => _steeringRange;
    public int MaxSteeringRange => Profiles.MaxSteeringRange(CurrentDeviceName(), _currentProfile);
    public double CenterSpring => _centerSpring;
#if !COMP
    public int NeutralButton => _neutralButton;
    public string NeutralButtonLabel => _neutralButton < 0 ? "Not set" : ButtonName(_neutralButton);
    public int SteeringActionButton => _actionButton;
    public int SteeringActionMaxPercent => _actionMax;
    public string SteeringActionMode => _actionMode;
    public string SteeringLimitSummary => _actionButton < 0 ? "Not set"
        : $"{ButtonName(_actionButton)}, max {_actionMax}%, {(_actionMode == "toggle" ? "toggle" : "hold")}";
#endif
    public string SessionTime => _sessionTime;
    public bool AutoStart => _autoStart;
    public bool StartMinimized => _startMinimized;
    public bool HideToTray => _hideToTray;
    public string ThemeMode => _themeMode;
    public Joy? Selected => _joy;
    public int NumAxes => _joy?.NumAxes ?? 0;
    public int NumButtons => _joy?.NumButtons ?? 0;
    public IReadOnlyDictionary<string, string> ButtonMapping => _buttonMapping;

    public string ButtonStatus => _buttonMapping.Count switch
    {
        0 => "No buttons mapped",
        1 => "1 button mapped",
        var n => $"{n} buttons mapped",
    };

    // ---- small helpers shared by the partial files ----

#if !COMP
    internal static int ButtonSetting(object? v)
    {
        if (v == null) return -1;
        var i = Json.ToInt(v, -1);
        return i < 0 ? -1 : i;
    }
#endif

    internal static JObj MapToJson(Dictionary<string, string> map)
    {
        var o = new JObj();
        foreach (var kv in map) o[kv.Key] = kv.Value;
        return o;
    }

    internal static Dictionary<string, string> MapFromJson(JObj? o)
    {
        var d = new Dictionary<string, string>();
        if (o == null) return d;
        foreach (var kv in o)
            if (kv.Value is string s) d[kv.Key] = s;
        return d;
    }

    string CurrentDeviceName()
    {
        if (_joy != null && _joy.Name.Length > 0) return _joy.Name;
        if (_currentDeviceIndex >= 0 && _currentDeviceIndex < _devices.Count) return DeviceNameOf(_devices[_currentDeviceIndex]);
        return "";
    }

    static string DeviceNameOf(string entry)
    {
        var i = entry.IndexOf(" (ID:", StringComparison.Ordinal);
        return i >= 0 ? entry.Substring(0, i) : entry;
    }

    static int DeviceIdOf(string entry, int fallback)
    {
        var i = entry.IndexOf("(ID: ", StringComparison.Ordinal);
        if (i < 0) return fallback;
        var s = entry.Substring(i + 5).TrimEnd(')');
        return int.TryParse(s, out var id) ? id : fallback;
    }

    public string ButtonName(int index)
    {
        var key = index.ToString();
        if (MouseSelected)
            return _buttonMapping.TryGetValue(key, out var mm) ? $"{MouseInput.Name(index)} ({mm})" : MouseInput.Name(index);
        return _buttonMapping.TryGetValue(key, out var m) ? $"Btn {key} ({m})" : $"Button {key}";
    }

    /// <summary>The bare name of an input: "BTN 3" on a controller, "Left click" or "W" on the mouse and keyboard.</summary>
    public string InputName(int index) => MouseSelected ? MouseInput.Name(index) : "BTN " + index;

    static Joy? OpenEntry(string entry, int index) =>
        entry == MouseInput.DeviceName ? InputHub.Instance.OpenMouse() : InputHub.Instance.Open(DeviceIdOf(entry, index));

    /// <summary>Freeze the current settings for the input thread.</summary>
    void Publish()
    {
        var mouse = MouseSelected;
        var toggles = _joy != null && _slots[_activeSlot].InversionToggles.TryGetValue(_joy.Name, out var saved)
            ? saved : Array.Empty<InversionToggle>();
        _joy?.SetToggles(toggles);
        _config = new MapConfig
        {
            // The mouse has no pedal axes; gas and brake come from buttons unless an axis is assigned
            Axes = mouse ? new[] { Math.Max(0, _steeringAxis), int.MaxValue, int.MaxValue } : Profiles.Axes(_currentProfile, _steeringAxis),
            InvertedButtons = InvertedButtons.ToArray(),
            InversionToggles = toggles,
            SteeringScale = _lastHardwareRange is int range && _steeringRange > 0 && range > _steeringRange
                ? (double)range / _steeringRange : 1,
            DeadzoneEnabled = _deadzoneEnabled,
            Deadzone = _deadzone,
            Square = _square,
            SquareArea = _squareArea,
            Curve = (_curve ?? "linear").ToLowerInvariant(),
            CurveLut = Curves.Lut((_curve ?? "linear").ToLowerInvariant(), _curvePoints),
            InvertGas = _invertGas,
            InvertBrake = _invertBrake,
            Pedals = Pedals.Copy(_pedalCal),
#if !COMP
            NeutralButton = _neutralButton,
            ActionButton = _actionButton,
            ActionMaxPercent = _actionMax,
            ActionMode = _actionMode,
#endif
            Buttons = MapConfig.BuildButtons(_buttonMapping),
            ButtonNames = new Dictionary<string, string>(_buttonMapping),
        };
        if (mouse) PublishMouse();
    }

    public void ToggleTheme()
    {
        _themeMode = Core.ThemeManager.IsDark ? "light" : "dark";
        Notify(nameof(ThemeMode));
        SaveSettings();
    }

    public void SetHideToTray(bool on)
    {
        _hideToTray = on;
        Notify(nameof(HideToTray));
        SaveSettings();
    }

    void UpdateSessionTime()
    {
        if (_sessionStart is not { } start || !_running)
        {
            _sessionTime = "";
        }
        else
        {
            var e = DateTime.UtcNow - start;
            _sessionTime = e.TotalHours >= 1 ? $"{(int)e.TotalHours}:{e.Minutes:00}:{e.Seconds:00}" : $"{e.Minutes}:{e.Seconds:00}";
        }
        Notify(nameof(SessionTime));
    }
}
