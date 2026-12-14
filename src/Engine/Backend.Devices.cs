using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>One slot as the Setup tab lists it.</summary>
public sealed record SlotInfo(int Index, string DeviceName, string Profile, bool Active, bool CombinedMode, string PedalDevice);

/// <summary>Pedal wizard state: rest snapshot, then press fully, then release, for gas, brake and an optional clutch.</summary>
sealed class PedalSetup
{
    public string Key = "";
    public string Source = "main";
    public Joy? TempPedals;
    public int Stage;
    public double[] Rest = Array.Empty<double>();
    public readonly Dictionary<string, PedalCal> Pending = new();
    public bool IncludeClutch;
    public int LastStep => IncludeClutch ? 9 : 6;
}

public sealed partial class Backend
{
    DispatcherTimer? _reconnectTimer;
    PedalSetup? _pedalSetup;

    public bool PedalSetupOpen => _pedalSetup != null;

    // ---- device list ----

    public void RefreshDevices()
    {
        if (_running) StopMapping();
        var keep = _joy?.Name;
        ClosePedals();
        InputHub.Instance.Close(_joy);
        _joy = null;
        if (!InputHub.Instance.Ready)
        {
            _devices = new List<string> { "No devices found" };
            Notify(nameof(Devices), nameof(NumAxes), nameof(NumButtons));
            return;
        }
        List<string> list;
        try
        {
            list = InputHub.Instance.Enumerate(rescan: true);
        }
        catch (Exception e)
        {
            Log.Write("Error scanning devices: " + e.Message);
            _devices = new List<string> { "Error scanning devices" };
            Notify(nameof(Devices));
            Status("Error scanning devices", Tone.Error);
            return;
        }
        _devices = list.Count > 0 ? list : new List<string> { "No devices found" };
        Notify(nameof(Devices), nameof(NumAxes), nameof(NumButtons));
        SlotsChanged?.Invoke();
        if (list.Count == 0)
        {
            Status("No input device detected", Tone.Warning);
            return;
        }
        if (!_initializing)
        {
            var again = keep == null ? -1 : list.FindIndex(e => DeviceNameOf(e) == keep);
            SelectDevice(again >= 0 ? again : 0);
        }
        Status("Ready to activate", Tone.Muted);
    }

    void RestoreDeviceSelection()
    {
        if (_currentDeviceIndex >= 0 && _currentDeviceIndex < _devices.Count && _devices[_currentDeviceIndex] != "No devices found")
            SelectDevice(_currentDeviceIndex);
    }

    void TryAutoStartEmulation()
    {
        if (!LaunchedFromStartup || !_autoStart || !_startMinimized) return;
        if (_currentDeviceIndex < _devices.Count && _devices[_currentDeviceIndex] != "No devices found")
        {
            if (_joy == null) SelectDevice(_currentDeviceIndex);
            After(500, StartMapping);
        }
    }

    /// <summary>A controller was plugged in or out. Refresh the list quietly and pick a lost device back up.</summary>
    void OnDevicesChanged()
    {
        if (_initializing) return;
        List<string> list;
        try { list = InputHub.Instance.Enumerate(rescan: false); }
        catch { return; }
        var selected = _joy?.Name ?? (_currentDeviceIndex < _devices.Count ? DeviceNameOf(_devices[_currentDeviceIndex]) : null);
        _devices = list.Count > 0 ? list : new List<string> { "No devices found" };
        if (selected != null)
        {
            var i = list.FindIndex(e => DeviceNameOf(e) == selected);
            if (i >= 0) _currentDeviceIndex = i;
        }
        Notify(nameof(Devices), nameof(CurrentDeviceIndex));
        SlotsChanged?.Invoke();
        if (_reconnectName != null) AttemptReconnect();
        else if (_joy == null && list.Count > 0 && !_running) SelectDevice(Math.Min(_currentDeviceIndex, list.Count - 1));
    }

    void OnDetached(Joy j)
    {
        if (j == _pedalJoy)
        {
            _pedalJoy = null;
            return;
        }
        if (j != _joy) return;
        var wasRunning = _running;
        _reconnectName = j.Name;
        if (wasRunning) StopMapping(quiet: true);
        _joy = null;
        Notify(nameof(NumAxes), nameof(NumButtons));
        Status("Device disconnected - attempting to reconnect...", Tone.Warning);
        _reconnectTimer ??= NewReconnectTimer();
        _reconnectTimer.Start();
    }

    DispatcherTimer NewReconnectTimer()
    {
        var t = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(3) };
        t.Tick += (_, _) => AttemptReconnect();
        return t;
    }

    void AttemptReconnect()
    {
        if (_reconnectName == null)
        {
            _reconnectTimer?.Stop();
            return;
        }
        List<string> list;
        try { list = InputHub.Instance.Enumerate(rescan: false); }
        catch { return; }
        var i = list.FindIndex(e => DeviceNameOf(e) == _reconnectName);
        if (i < 0) return;
        _reconnectTimer?.Stop();
        _reconnectName = null;
        _devices = list;
        Notify(nameof(Devices));
        SelectDevice(i);
        Status("Device reconnected!", Tone.Success);
    }

    // ---- selection ----

    /// <summary>
    /// Open a device. A new device takes its saved profile, steering axis, pedals and buttons (or detected defaults).
    /// With <paramref name="keepSettings"/> (slot switch, import) the current settings stay as they are.
    /// </summary>
    public void SelectDevice(int index, bool keepSettings = false)
    {
        if (_running)
        {
            Status("Stop emulation before changing device", Tone.Warning);
            Notify(nameof(CurrentDeviceIndex));
            return;
        }
        if (index < 0 || index >= _devices.Count) return;

        // Keep the outgoing device's buttons if the user configured them
        if (_joy != null && _userConfiguredDevices.TryGetValue(_joy.Name, out var configured) && configured)
            _userButtonOverrides[_joy.Name] = new Dictionary<string, string>(_buttonMapping);

        _currentDeviceIndex = index;
        _lastHardwareRange = null;
        InputHub.Instance.Close(_joy);
        _joy = null;
        try
        {
            _joy = OpenEntry(_devices[index], index);
            if (_joy == null) throw new InvalidOperationException("Device not available");
        }
        catch (Exception e)
        {
            Log.Write("Error selecting device: " + e.Message);
            Notify(nameof(CurrentDeviceIndex), nameof(NumAxes), nameof(NumButtons));
            Status("Error selecting device: " + e.Message, Tone.Error);
            return;
        }

        var name = _joy.Name;
        if (!keepSettings)
        {
            _pedalCal = _userPedalCals.TryGetValue(PedalDeviceKey(), out var cal) ? Pedals.Copy(cal) : new();
            _steeringAxis = _userSteeringAxes.TryGetValue(name, out var axis) ? axis : -1;

            if (_userProfileOverrides.TryGetValue(name, out var over) && Profiles.Exists(over))
            {
                _currentProfile = over;
                _profileSource = "user_override";
            }
            else if (Profiles.Detect(name) is { } detected)
            {
                _currentProfile = detected;
                _profileSource = "auto_detected";
            }

            _loadingButtonMappings = true;
            if (_userConfiguredDevices.TryGetValue(name, out var c) && c)
                _buttonMapping = _userButtonOverrides.TryGetValue(name, out var m) ? new Dictionary<string, string>(m) : new();
            else
                _buttonMapping = Profiles.DefaultButtonsFor(name) ?? new();
            _loadingButtonMappings = false;
            ButtonMappingsChanged?.Invoke();
        }

        Publish();
        NotifyAll();
        Status("Ready to activate", Tone.Muted);
        if (!_initializing) SaveSettings();
        Reassert(pulse: true);
    }

    public void SelectProfile(string profile)
    {
        if (!Profiles.Exists(profile) || profile == _currentProfile) return;
        _currentProfile = profile;
        _profileSource = "user_selected";
        if (_joy != null) _userProfileOverrides[_joy.Name] = profile;
        if (_steeringRange > MaxSteeringRange) _steeringRange = MaxSteeringRange;
        Notify(nameof(CurrentProfile), nameof(ProfileDescription), nameof(MaxSteeringRange), nameof(SteeringRange));
        SaveSettings();
    }

    // ---- simple settings ----

    public void SetInvertGas(bool v) { _invertGas = v; Notify(nameof(InvertGas)); SaveSettings(); }
    public void SetInvertBrake(bool v) { _invertBrake = v; Notify(nameof(InvertBrake)); SaveSettings(); }
    public void SetSquareInput(bool v) { _square = v; Notify(nameof(SquareInput)); SaveSettings(); }
    public void SetSquareArea(double v)
    {
        v = Math.Max(0, Math.Min(0.99, v));
        if (Math.Abs(v - _squareArea) < 1e-9) return;
        _squareArea = v;
        Notify(nameof(SquareArea));
        SaveSettings();
    }
    public void SetDeadzoneEnabled(bool v) { _deadzoneEnabled = v; Notify(nameof(DeadzoneEnabled)); SaveSettings(); }
    public void SetDeadzone(double v)
    {
        v = Math.Max(0, Math.Min(0.99, v));
        if (Math.Abs(v - _deadzone) < 1e-9) return;
        _deadzone = v;
        Notify(nameof(Deadzone));
        SaveSettings();
    }

#if !COMP
    public void SetNeutralButton(int button)
    {
        _neutralButton = button < 0 ? -1 : button;
        Notify(nameof(NeutralButton), nameof(NeutralButtonLabel));
        SaveSettings();
        if (button < 0) Status("Neutral steering button cleared", Tone.Muted);
        else Status($"Neutral steering button set to {ButtonName(button)}", Tone.Success);
    }

    public void SetSteeringLimit(int button, int maxPercent, string mode)
    {
        _actionButton = button < 0 ? -1 : button;
        _actionMax = Math.Max(0, Math.Min(100, maxPercent));
        var m = (mode ?? "hold").Trim().ToLowerInvariant();
        _actionMode = m is "hold" or "toggle" ? m : "hold";
        _toggle.Reset();
        Notify(nameof(SteeringActionButton), nameof(SteeringActionMaxPercent), nameof(SteeringActionMode), nameof(SteeringLimitSummary));
        SaveSettings();
        if (button < 0) Status("Steering limit cleared", Tone.Muted);
        else Status($"Steering limit button set to {ButtonName(button)}", Tone.Success);
    }
#endif

    public void SetAutoStart(bool on)
    {
        _autoStart = on;
        var ok = on ? Core.AutoStart.Enable(_startMinimized) : Core.AutoStart.Disable();
        if (!ok)
        {
            _autoStart = !on;
            Status(on ? "Failed to enable auto-start" : "Failed to disable auto-start", Tone.Error);
        }
        else Status(on ? "Auto-start enabled" : "Auto-start disabled", on ? Tone.Success : Tone.Muted);
        Notify(nameof(AutoStart));
        SaveSettings();
    }

    public void SetStartMinimized(bool on)
    {
        _startMinimized = on;
        Notify(nameof(StartMinimized));
        if (_autoStart) ApplyAutoStart();
        SaveSettings();
    }

    void ApplyAutoStart()
    {
        if (Environment.GetEnvironmentVariable("TRUEAXIS_SKIP_STARTUP_SYNC") == "1") return;
        if (_autoStart) Core.AutoStart.Enable(_startMinimized);
        else Core.AutoStart.Disable();
    }

    // ---- buttons ----

    public string GetButtonMapping(int index) => _buttonMapping.TryGetValue(index.ToString(), out var m) ? m : Profiles.Disabled;

    public IReadOnlyList<int> InvertedButtons => _joy != null && _slots[_activeSlot].InvertedButtons.TryGetValue(_joy.Name, out var indices)
        ? indices : Array.Empty<int>();

    public IReadOnlyList<InversionToggle> InversionToggles => _config.InversionToggles;
    public bool IsButtonInverted(int index) => _config.IsInverted(index);

    public void SetInversionToggle(int target, int button, bool closed = false)
    {
        if (_joy is not { Attached: true } || target < 0 || target >= _joy.NumButtons || button >= _joy.NumButtons) return;
        var devices = _slots[_activeSlot].InversionToggles;
        var toggles = InversionToggles.Where(t => t.Target != target).ToList();
        if (button >= 0) toggles.Add(new InversionToggle(target, button, closed));
        if (toggles.Count == 0) devices.Remove(_joy.Name);
        else devices[_joy.Name] = toggles.ToArray();
        if (_initializing || ReadOnly) Publish();
        else SaveSettings();
    }

    public void SetButtonInverted(int index, bool inverted)
    {
        if (_joy == null || index < 0 || index >= _joy.NumButtons) return;
        var indices = new SortedSet<int>(InvertedButtons);
        if (!(inverted ? indices.Add(index) : indices.Remove(index))) return;
        var devices = _slots[_activeSlot].InvertedButtons;
        if (indices.Count == 0) devices.Remove(_joy.Name);
        else devices[_joy.Name] = indices.ToArray();
        if (_initializing || ReadOnly) Publish();
        else SaveSettings();
    }

    public void SetButtonMapping(int index, string output)
    {
        if (Profiles.IsHeader(output)) return;
        var key = index.ToString();
        if (output == Profiles.Disabled || string.IsNullOrEmpty(output)) _buttonMapping.Remove(key);
        else _buttonMapping[key] = output;
        if (_loadingButtonMappings) return;
        MarkConfigured();
        Publish();
        SaveButtonMapping();
        SaveSettings(force: true);
    }

    /// <summary>Replace every mapping at once (button dialog Save, Auto-Configure).</summary>
    public void SetButtonMappings(Dictionary<string, string> map)
    {
        _buttonMapping = map.Where(kv => kv.Value != Profiles.Disabled && !Profiles.IsHeader(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        MarkConfigured();
        Publish();
        SaveButtonMapping();
        SaveSettings(force: true);
        ButtonMappingsChanged?.Invoke();
#if COMP
        Notify(nameof(ButtonStatus));
#else
        Notify(nameof(ButtonStatus), nameof(NeutralButtonLabel), nameof(SteeringLimitSummary));
#endif
    }

    /// <summary>Setup wizard: map the first pressed button to an Xbox output.</summary>
    public void CalibrateButton(int index, string output)
    {
        _buttonMapping[index.ToString()] = output;
        MarkConfigured();
        Publish();
        ButtonMappingsChanged?.Invoke();
        Notify(nameof(ButtonStatus));
    }

    public void FinishCalibration()
    {
        if (_joy == null) return;
        SaveSettings();
        SaveButtonMapping();
        Status("Button calibration complete!", Tone.Success);
    }

    public Dictionary<string, string>? DefaultButtons() => _joy == null ? null : Profiles.DefaultButtonsFor(_joy.Name);

    void MarkConfigured()
    {
        if (_joy == null) return;
        _userButtonOverrides[_joy.Name] = new Dictionary<string, string>(_buttonMapping);
        _userConfiguredDevices[_joy.Name] = true;
    }

    public sealed class ButtonCapture
    {
        readonly Backend _backend;
        readonly List<int> _pressed = new();
        Joy? _device;
        bool[] _rest = Array.Empty<bool>();
        double[] _axes = Array.Empty<double>();
        bool[] _buttons = Array.Empty<bool>();
        bool[] _previous = Array.Empty<bool>();
        public bool Held { get; private set; }

        public ButtonCapture(Backend backend)
        {
            _backend = backend;
            PressedButtons();
        }

        public bool NormallyClosed(int index) => _rest[index];

        public IReadOnlyList<int> PressedButtons()
        {
            _pressed.Clear();
            Held = false;
            var joy = _backend._joy;
            if (joy == null)
            {
                _device = null;
                return _pressed;
            }
            joy.Snapshot(ref _axes, ref _buttons);
            if (joy != _device || _buttons.Length != _rest.Length)
            {
                _device = joy;
                // A closed switch can be at rest. Capture only changes away from the opening sample.
                _rest = joy.Virtual ? new bool[_buttons.Length] : (bool[])_buttons.Clone();
                _previous = new bool[_buttons.Length];
            }
            else
            {
                for (var i = joy.Virtual ? 1 : 0; i < _buttons.Length; i++)
                {
                    if (_buttons[i] == _rest[i]) continue;
                    Held = true;
                    if (_buttons[i] != _previous[i]) _pressed.Add(i);
                }
            }
            (_previous, _buttons) = (_buttons, _previous);
            return _pressed;
        }
    }

    public (double[] Axes, bool[] Buttons) Snapshot() => _joy?.Snapshot(_config) ?? (Array.Empty<double>(), Array.Empty<bool>());

    // ---- axis inspector ----

    string PedalDeviceKey()
    {
        var slot = _slots[_activeSlot];
        return Json.Write(new List<object?> { CurrentDeviceName(), slot.CombinedMode ? slot.CombinedPedalDeviceName : "" }, indent: false);
    }

    public string AxisAssignment(int axis)
    {
        var map = Profiles.Axes(_currentProfile, _steeringAxis);
        var result = new List<string>();
        if (map[0] == axis) result.Add("Steer");
        var slot = _slots[_activeSlot];
        foreach (var (name, label, idx) in new[] { ("gas", "Gas", 1), ("brake", "Brake", 2), ("clutch", "Clutch", -1) })
        {
            bool matches;
            if (_pedalCal.TryGetValue(name, out var item)) matches = item.Source == "main" && item.Axis == axis;
            else matches = idx >= 0 && !slot.CombinedMode && map[idx] == axis;
            if (matches) result.Add(label);
        }
        return string.Join(", ", result);
    }

    public void SetAxisMapping(int axis, string target)
    {
        if (_running || _pedalSetup != null)
        {
            Status("Stop emulation and close the wizard before assigning axes", Tone.Warning);
            return;
        }
        if (_joy == null || axis < 0 || axis >= _joy.NumAxes || target is not ("steering" or "gas" or "brake" or "clutch"))
        {
            Status("Choose an available input axis", Tone.Warning);
            return;
        }
        if (target == "steering")
        {
            _steeringAxis = axis;
            _userSteeringAxes[CurrentDeviceName()] = axis;
        }
        else
        {
            if (!_pedalCal.TryGetValue(target, out var prev) || prev.Axis != axis || prev.Source != "main")
            {
                _pedalCal = Pedals.Copy(_pedalCal);
                _pedalCal[target] = new PedalCal { Axis = axis, Source = "main", Rest = 0, Full = 1 };
            }
            _userPedalCals[PedalDeviceKey()] = Pedals.Copy(_pedalCal);
        }
        Notify(nameof(ClutchMapped), nameof(InvertClutch));
        SaveSettings(force: true);
        var message = $"Axis {axis} mapped to {target}.";
        if (target != "steering") message += " If pressed at rest, use Invert or Calibrate pedals.";
        Status(message, Tone.Success);
    }

    public void DisableClutch()
    {
        if (_pedalSetup != null)
        {
            Status("Finish or cancel pedal setup before disabling clutch", Tone.Warning);
            return;
        }
        if (!ClutchMapped) return;
        var cal = Pedals.Copy(_pedalCal);
        cal.Remove("clutch");
        _pedalCal = cal;
        _userPedalCals[PedalDeviceKey()] = Pedals.Copy(cal);
        Notify(nameof(ClutchMapped), nameof(InvertClutch));
        SaveSettings(force: true);
        Status("Clutch disabled. Assign an axis or use Setup wizard to enable it again.", Tone.Success);
    }

    public void SetInvertClutch(bool v)
    {
        if (!_pedalCal.TryGetValue("clutch", out var c)) return;
        _pedalCal = Pedals.Copy(_pedalCal);
        _pedalCal["clutch"].Invert = v;
        _userPedalCals[PedalDeviceKey()] = Pedals.Copy(_pedalCal);
        Notify(nameof(InvertClutch));
        SaveSettings();
    }

    // ---- pedal wizard ----

    /// <summary>Start the wizard. Returns an error to show, or "" when it can start.</summary>
    public string BeginPedalSetup()
    {
        CancelPedalSetup();
        if (_joy == null) return "Select a device before starting setup.";
        if (_running) return "Stop emulation before calibrating pedals.";
        var slot = _slots[_activeSlot];
        var setup = new PedalSetup { Key = PedalDeviceKey(), Source = slot.CombinedMode ? "pedals" : "main" };
        if (slot.CombinedMode && _pedalJoy == null) setup.TempPedals = _pedalJoy = OpenPedals(slot);
        _pedalSetup = setup;
        return "";
    }

    public bool EnableClutchSetup()
    {
        if (_pedalSetup is not { Stage: 6 }) return false;
        _pedalSetup.IncludeClutch = true;
        return true;
    }

    double[] SetupAxes()
    {
        var s = _pedalSetup;
        if (s == null || s.Key != PedalDeviceKey()) return Array.Empty<double>();
        var joy = s.Source == "pedals" ? _pedalJoy : _joy;
        return joy?.Snapshot().Axes ?? Array.Empty<double>();
    }

    int DetectPedalAxis(double[] axes, int selected)
    {
        var rest = _pedalSetup!.Rest;
        if (axes.Length != rest.Length || axes.Length == 0) return -1;
        if (selected >= 0 && selected < axes.Length) return Math.Abs(axes[selected] - rest[selected]) >= 0.15 ? selected : -1;
        var changes = axes.Select((a, i) => (Change: Math.Abs(a - rest[i]), Index: i)).OrderByDescending(c => c.Change).ThenByDescending(c => c.Index).ToList();
        if (changes[0].Change < 0.15) return -1;
        // Several axes moving together need an explicit choice
        if (changes.Count > 1 && changes[0].Change - changes[1].Change < 0.08) return -1;
        return changes[0].Index;
    }

    static readonly string[] PedalOrder = { "gas", "brake", "clutch" };

    /// <summary>Live view for the wizard: axis count, progress 0..1 and the detected axis.</summary>
    public (int AxisCount, double Value, int Detected) PedalSetupPreview(int step, int selected)
    {
        var axes = SetupAxes();
        var s = _pedalSetup;
        if (s == null || step >= s.LastStep) return (axes.Length, 0, -1);
        if (step % 3 == 1)
        {
            var axis = DetectPedalAxis(axes, selected);
            return (axes.Length, axis >= 0 ? Math.Abs(axes[axis] - s.Rest[axis]) : 0, axis);
        }
        if (step % 3 == 2)
            return (axes.Length, Pedals.Value(PedalOrder[step / 3], axes, axes, s.Pending, new[] { 0, 0, 0 }), -1);
        return (axes.Length, 0, -1);
    }

    /// <summary>Capture the current step. Returns an error to show, or "" when the wizard moved on.</summary>
    public string CapturePedalSetup(int step, int selected)
    {
        var s = _pedalSetup;
        if (s == null || s.Key != PedalDeviceKey()) return "Select a device, stop emulation, and reopen setup.";
        if (step != s.Stage) return "Reopen setup to restart calibration.";
        var axes = SetupAxes();
        if (axes.Length == 0) return "No pedal input received. Check the selected device and connection.";
        if (step == s.LastStep)
        {
            var json = new JObj();
            foreach (var kv in s.Pending)
                json[kv.Key] = new JObj { ["axis"] = (long)kv.Value.Axis, ["rest"] = kv.Value.Rest, ["full"] = kv.Value.Full, ["source"] = kv.Value.Source };
            _pedalCal = Pedals.Normalize(json);
            _userPedalCals[s.Key] = Pedals.Copy(_pedalCal);
            _invertGas = _invertBrake = false;
            Notify(nameof(InvertGas), nameof(InvertBrake), nameof(ClutchMapped), nameof(InvertClutch));
            SaveSettings(force: true);
            Status("Pedal calibration saved", Tone.Success);
        }
        else if (step % 3 == 0)
        {
            s.Rest = (double[])axes.Clone();
        }
        else if (step % 3 == 1)
        {
            var axis = DetectPedalAxis(axes, selected);
            if (axis < 0) return "Hold only this pedal fully down. If several axes move, choose its axis above.";
            var item = new PedalCal { Axis = axis, Rest = s.Rest[axis], Full = axes[axis], Source = s.Source };
            foreach (var prev in s.Pending.Values)
                if (prev.Axis == axis && (prev.Full - prev.Rest) * (item.Full - item.Rest) > 0)
                    return "This pedal is already assigned. Move the requested pedal or select another axis.";
            s.Pending[PedalOrder[step / 3]] = item;
        }
        else
        {
            var item = s.Pending[PedalOrder[step / 3]];
            if (item.Axis >= axes.Length || Math.Abs(axes[item.Axis] - item.Rest) > Math.Abs(item.Full - item.Rest) * 0.10)
                return "Release the pedal fully before confirming.";
        }
        s.Stage++;
        return "";
    }

    public void CancelPedalSetup()
    {
        var s = _pedalSetup;
        _pedalSetup = null;
        if (s?.TempPedals != null && !_running) ClosePedals();
    }

    // ---- combined pedals ----

    Joy? OpenPedals(DeviceSlot slot)
    {
        if (!slot.CombinedMode || slot.CombinedPedalDeviceName.Length == 0) return null;
        var i = _devices.FindIndex(e => DeviceNameOf(e) == slot.CombinedPedalDeviceName);
        if (i < 0) return null;
        try { return OpenEntry(_devices[i], i); }
        catch (Exception e)
        {
            Log.Write("Pedal device: " + e.Message);
            return null;
        }
    }

    void ClosePedals()
    {
        InputHub.Instance.Close(_pedalJoy);
        _pedalJoy = null;
    }

    // ---- slots ----

    public int ActiveSlot => _activeSlot;

    public List<SlotInfo> Slots => _slots.Select((s, i) => new SlotInfo(i,
        s.DeviceName.Length > 0 ? s.DeviceName : "No device", s.Profile, i == _activeSlot, s.CombinedMode, s.CombinedPedalDeviceName)).ToList();

    public void SetActiveSlot(int index)
    {
        if (index < 0 || index >= _slots.Count || index == _activeSlot) return;
        if (_running)
        {
            Status("Stop emulation before switching slots", Tone.Warning);
            return;
        }
        SyncSlotFromUi(_activeSlot);
        _activeSlot = index;
        SyncUiFromSlot(index);
        var slot = _slots[index];
        var dev = slot.DeviceName.Length > 0 ? _devices.FindIndex(e => DeviceNameOf(e) == slot.DeviceName) : -1;
        if (dev < 0 && slot.DeviceIndex >= 0 && slot.DeviceIndex < _devices.Count) dev = slot.DeviceIndex;
        if (dev >= 0) SelectDevice(dev, keepSettings: true);
        SlotsChanged?.Invoke();
        SaveSettings();
    }

    public void AddSlot()
    {
        if (_slots.Count >= 4)
        {
            Status("Maximum 4 device slots allowed", Tone.Warning);
            return;
        }
        _slots.Add(new DeviceSlot(_slots.Count));
        SlotsChanged?.Invoke();
        Status($"Added device slot {_slots.Count}", Tone.Success);
        SaveSettings();
    }

    public void RemoveSlot(int index)
    {
        if (index <= 0 || index >= _slots.Count) return;
        if (_running && index == _activeSlot)
        {
            Status("Stop emulation before removing this slot", Tone.Warning);
            return;
        }
        _slots.RemoveAt(index);
        for (var i = 0; i < _slots.Count; i++) _slots[i].SlotId = i;
        if (_activeSlot == index)
        {
            _activeSlot = 0;
            SyncUiFromSlot(0);
        }
        else if (_activeSlot > index) _activeSlot--;
        SlotsChanged?.Invoke();
        SaveSettings();
    }

    public void AssignDeviceToSlot(int slotIndex, int deviceIndex)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Count || deviceIndex < 0 || deviceIndex >= _devices.Count) return;
        if (_running && slotIndex == _activeSlot)
        {
            Status("Stop emulation before changing device", Tone.Warning);
            return;
        }
        var slot = _slots[slotIndex];
        slot.DeviceIndex = deviceIndex;
        slot.DeviceName = DeviceNameOf(_devices[deviceIndex]);
        if (slotIndex == _activeSlot) SelectDevice(deviceIndex);
        SlotsChanged?.Invoke();
        SaveSettings();
    }

    public void SetSlotCombinedMode(int slotIndex, bool on)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Count) return;
        if (_running || _pedalSetup != null)
        {
            Status("Stop emulation and close setup before changing pedal devices", Tone.Warning);
            SlotsChanged?.Invoke();
            return;
        }
        _slots[slotIndex].CombinedMode = on;
        if (slotIndex == _activeSlot)
        {
            _pedalCal = _userPedalCals.TryGetValue(PedalDeviceKey(), out var cal) ? Pedals.Copy(cal) : new();
            Notify(nameof(ClutchMapped), nameof(InvertClutch));
        }
        SlotsChanged?.Invoke();
        SaveSettings();
    }

    public void SetSlotPedalDevice(int slotIndex, int deviceIndex)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Count || deviceIndex < 0 || deviceIndex >= _devices.Count) return;
        if (_running || _pedalSetup != null)
        {
            Status("Stop emulation and close setup before changing pedal devices", Tone.Warning);
            SlotsChanged?.Invoke();
            return;
        }
        _slots[slotIndex].CombinedPedalDeviceName = DeviceNameOf(_devices[deviceIndex]);
        if (slotIndex == _activeSlot)
        {
            _pedalCal = _userPedalCals.TryGetValue(PedalDeviceKey(), out var cal) ? Pedals.Copy(cal) : new();
            Notify(nameof(ClutchMapped), nameof(InvertClutch));
        }
        SlotsChanged?.Invoke();
        SaveSettings();
    }
}
