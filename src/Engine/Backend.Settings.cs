using System;
using System.Collections.Generic;
using System.Linq;
using TrueAxis.Core;

namespace TrueAxis.Engine;

public sealed partial class Backend
{
    void LoadButtonMapping()
    {
        _loadingButtonMappings = true;
        try
        {
            if (Json.LoadWithBackup(Paths.Buttons) is JObj o) _buttonMapping = MapFromJson(o);
        }
        catch (Exception e)
        {
            Log.Write("Error loading button mapping: " + e.Message);
        }
        _loadingButtonMappings = false;
    }

    void SaveButtonMapping(bool force = false)
    {
        if (ReadOnly || (!force && _initializing)) return;
        try
        {
            Json.SaveAtomic(Paths.Buttons, MapToJson(_buttonMapping));
        }
        catch (Exception e)
        {
            Log.Write("Error saving button mapping: " + e.Message);
        }
        Notify(nameof(ButtonStatus));
    }

    void LoadSettings()
    {
        JObj s;
        try
        {
            if (Json.LoadWithBackup(Paths.Settings) is not JObj o) return;
            s = o;
        }
        catch (Exception e)
        {
            Log.Write("Error loading settings: " + e.Message);
            return;
        }

        _autoStart = s.Bool("auto_start");
        _startMinimized = s.Bool("start_minimized");
        if (s.Obj("tray_settings") is { } tray) _hideToTray = tray.Bool("hide_to_tray");

        _userProfileOverrides = MapFromJson(s.Obj("user_profile_overrides"));
        _userButtonOverrides = new();
        if (s.Obj("user_button_overrides") is { } ubo)
            foreach (var kv in ubo)
                if (kv.Value is JObj m) _userButtonOverrides[kv.Key] = MapFromJson(m);
        _userConfiguredDevices = new();
        if (s.Obj("user_configured_devices") is { } ucd)
            foreach (var kv in ucd)
                _userConfiguredDevices[kv.Key] = Json.ToBool(kv.Value);

        _steeringAxis = Math.Max(-1, s.Int("steering_axis", -1));
        _userSteeringAxes = new();
        if (s.Obj("user_steering_axes") is { } usa)
            foreach (var kv in usa)
                _userSteeringAxes[kv.Key] = Math.Max(-1, Json.ToInt(kv.Value, -1));
        _userPedalCals = new();
        if (s.Obj("user_pedal_calibrations") is { } upc)
            foreach (var kv in upc)
                _userPedalCals[kv.Key] = Pedals.Normalize(kv.Value);
        _pedalCal = Pedals.Normalize(s["pedal_calibration"]);

        _invertGas = s.Bool("invert_gas");
        _invertBrake = s.Bool("invert_brake");
        _square = s.Bool("square_input");
        _squareArea = s.Num("square_area", 0.5);
        _deadzoneEnabled = s.Bool("deadzone_enabled");
        _deadzone = s.Num("deadzone");
        _curve = s.Str("sensitivity_curve", "linear");
        _curvePoints = Curves.Normalize(s["curve_points"]);
        _mouse = MouseSettings.FromJson(s.Obj("mouse_mode"));
        MouseInput.Instance.Settings = _mouse.Clone();
        if (s.Has("theme_mode"))
        {
            var t = s.Str("theme_mode").Trim().ToLowerInvariant();
            _themeMode = t is "light" or "dark" ? t : "light";
        }
        _steeringRange = s.Int("steering_range", 900);
        _centerSpring = s.Num("center_spring");
        _gameLights = s.Bool("game_lights");
        if (s.Arr("moza_effects") is { } effects)
            for (var i = 0; i < Math.Min(effects.Count, _mozaEffects.Length); i++)
                _mozaEffects[i] = effects[i] == null ? null : Json.ToDouble(effects[i]);
        _centerSpringWidth = s.Num("center_spring_width", 0.05);
        _rampWidth = s.Num("center_spring_ramp_width", 5.0);
#if !COMP
        _neutralButton = ButtonSetting(s["neutral_steering_button"]);
        _actionButton = ButtonSetting(s["steering_action_button"]);
        _actionMax = Math.Max(0, Math.Min(100, s.Int("steering_action_max_percent")));
        var mode = s.Str("steering_action_mode", "hold").ToLowerInvariant();
        _actionMode = mode is "hold" or "toggle" ? mode : "hold";
#endif
        if (s.Has("current_profile"))
        {
            _currentProfile = Profiles.Exists(s.Str("current_profile")) ? s.Str("current_profile") : Profiles.Default;
            _profileSource = "saved";
        }
        _currentDeviceIndex = Math.Max(0, s.Int("current_device_index"));

        if (s.Arr("device_slots") is { } list)
        {
            _slots = new List<DeviceSlot>();
            foreach (var item in list)
                if (item is JObj o && _slots.Count < 4) _slots.Add(DeviceSlot.FromJson(_slots.Count, o));
            if (_slots.Count == 0) _slots.Add(new DeviceSlot(0));
            _activeSlot = s.Int("active_slot_index");
            if (_activeSlot < 0 || _activeSlot >= _slots.Count) _activeSlot = 0;
#if !COMP
            var a = _slots[_activeSlot];
            _neutralButton = a.NeutralSteeringButton;
            _actionButton = a.SteeringActionButton;
            _actionMax = a.SteeringActionMaxPercent;
            _actionMode = a.SteeringActionMode;
#endif
        }
        else
        {
            // Settings from before slots: slot 0 takes the single-device settings
            SyncSlotFromUi(0);
        }
        Notify(nameof(GameLights));
        SyncTrackmaniaLights();
        Publish();
    }

    /// <summary>Save settings. Without force the write is coalesced over 250 ms, as 4.x did.</summary>
    public void SaveSettings(bool force = false)
    {
        if (ReadOnly || (!force && _initializing)) return;
        SyncSlotFromUi(_activeSlot);
        Publish();
        if (!force)
        {
            Restart(_saveTimer);
            return;
        }
        _saveTimer.Stop();
        try
        {
            // Keep keys this file does not manage
            var s = Json.LoadWithBackup(Paths.Settings) as JObj ?? new JObj();
            s["auto_start"] = _autoStart;
            s["start_minimized"] = _startMinimized;
            s["invert_gas"] = _invertGas;
            s["invert_brake"] = _invertBrake;
            s["pedal_calibration"] = Pedals.ToJson(_pedalCal);
            s["steering_axis"] = (long)_steeringAxis;
            var usa = new JObj();
            foreach (var kv in _userSteeringAxes) usa[kv.Key] = (long)kv.Value;
            s["user_steering_axes"] = usa;
            var upc = new JObj();
            foreach (var kv in _userPedalCals) upc[kv.Key] = Pedals.ToJson(kv.Value);
            s["user_pedal_calibrations"] = upc;
            s["square_input"] = _square;
            s["square_area"] = _squareArea;
            s["deadzone_enabled"] = _deadzoneEnabled;
            s["deadzone"] = _deadzone;
            s["sensitivity_curve"] = _curve;
            s["curve_points"] = _curvePoints == null ? null : Curves.ToJson(_curvePoints);
            s["mouse_mode"] = _mouse.ToJson();
            s["theme_mode"] = _themeMode;
            s["steering_range"] = (long)_steeringRange;
            s["center_spring"] = _centerSpring;
            s["moza_effects"] = _mozaEffects.Select(v => v is { } d ? (object?)d : null).ToList();
            s["game_lights"] = _gameLights;
            s["center_spring_width"] = _centerSpringWidth;
            s["center_spring_ramp"] = false;
            s["center_spring_ramp_width"] = _rampWidth;
#if COMP
            s.Remove("neutral_steering_button");
            s.Remove("steering_action_button");
            s.Remove("steering_action_max_percent");
            s.Remove("steering_action_mode");
            s.Remove("macros");
            s.Remove("macro_triggers");
#else
            s["neutral_steering_button"] = (long)_neutralButton;
            s["steering_action_button"] = (long)_actionButton;
            s["steering_action_max_percent"] = (long)_actionMax;
            s["steering_action_mode"] = _actionMode;
#endif
            s["current_profile"] = _currentProfile;
            s["current_device_index"] = (long)_currentDeviceIndex;
            s["user_profile_overrides"] = MapToJson(_userProfileOverrides);
            var ubo = new JObj();
            foreach (var kv in _userButtonOverrides) ubo[kv.Key] = MapToJson(kv.Value);
            s["user_button_overrides"] = ubo;
            var ucd = new JObj();
            foreach (var kv in _userConfiguredDevices) ucd[kv.Key] = kv.Value;
            s["user_configured_devices"] = ucd;
            s["device_slots"] = _slots.Select(x => (object?)x.ToJson()).ToList();
            s["active_slot_index"] = (long)_activeSlot;
            var tray = s.Obj("tray_settings") ?? new JObj();
            tray["hide_to_tray"] = _hideToTray;
            s["tray_settings"] = tray;
            Json.SaveAtomic(Paths.Settings, s);
        }
        catch (Exception e)
        {
            Log.Write("Error saving settings: " + e.Message);
        }
    }

    /// <summary>Write everything now. Called on exit and before an update hands over.</summary>
    public void SaveAll()
    {
        SaveSettings(force: true);
        SaveButtonMapping(force: true);
#if !COMP
        SaveMacros();
#endif
    }

    void SyncSlotFromUi(int index)
    {
        if (index < 0 || index >= _slots.Count) return;
        var s = _slots[index];
        s.Profile = _currentProfile;
        s.ButtonMapping = new Dictionary<string, string>(_buttonMapping);
        s.InvertGas = _invertGas;
        s.InvertBrake = _invertBrake;
        s.PedalCalibration = Pedals.Copy(_pedalCal);
        s.SteeringAxis = _steeringAxis;
        s.SquareInput = _square;
        s.SquareArea = _squareArea;
        s.DeadzoneEnabled = _deadzoneEnabled;
        s.Deadzone = _deadzone;
        s.SensitivityCurve = _curve;
        s.CurvePoints = _curvePoints == null ? null : new List<CurvePoint>(_curvePoints);
        s.SteeringRange = _steeringRange;
        s.CenterSpring = _centerSpring;
        s.CenterSpringWidth = _centerSpringWidth;
        s.CenterSpringRampWidth = _rampWidth;
#if !COMP
        s.NeutralSteeringButton = _neutralButton;
        s.SteeringActionButton = _actionButton;
        s.SteeringActionMaxPercent = _actionMax;
        s.SteeringActionMode = _actionMode;
#endif
        s.DeviceIndex = _currentDeviceIndex;
    }

    void SyncUiFromSlot(int index)
    {
        if (index < 0 || index >= _slots.Count) return;
        var s = _slots[index];
        _currentProfile = s.Profile;
        _buttonMapping = new Dictionary<string, string>(s.ButtonMapping);
        _invertGas = s.InvertGas;
        _invertBrake = s.InvertBrake;
        _pedalCal = Pedals.Copy(s.PedalCalibration);
        _steeringAxis = s.SteeringAxis;
        _square = s.SquareInput;
        _squareArea = s.SquareArea;
        _deadzoneEnabled = s.DeadzoneEnabled;
        _deadzone = s.Deadzone;
        _curve = s.SensitivityCurve;
        _curvePoints = s.CurvePoints == null ? null : new List<CurvePoint>(s.CurvePoints);
        _steeringRange = s.SteeringRange;
        _centerSpring = s.CenterSpring;
        _centerSpringWidth = s.CenterSpringWidth;
        _rampWidth = s.CenterSpringRampWidth;
#if !COMP
        _neutralButton = s.NeutralSteeringButton;
        _actionButton = s.SteeringActionButton;
        _actionMax = s.SteeringActionMaxPercent;
        _actionMode = s.SteeringActionMode;
        _toggle.Reset();
#endif
        if (s.DeviceIndex >= 0 && s.DeviceIndex < _devices.Count) _currentDeviceIndex = s.DeviceIndex;
        Publish();
        ButtonMappingsChanged?.Invoke();
        NotifyAll();
    }

    /// <summary>Every bindable property changed (slot switch, import).</summary>
    void NotifyAll() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));

    // ---- export / import (same file format as 4.x) ----

    public static string DefaultExportName => $"{Paths.AppName}_Settings_{DateTime.Now:yyyyMMdd_HHmmss}.json";

    public void ExportSettings(string path)
    {
        try
        {
            SaveSettings(force: true);
            var stored = Json.LoadWithBackup(Paths.Settings) as JObj ?? new JObj();
            var settings = new JObj();
            foreach (var key in ExportKeys)
                if (stored.Has(key)) settings[key] = Json.Clone(stored[key]);
            settings["button_mapping"] = MapToJson(_buttonMapping);
            settings["device_slots"] = Json.Clone(stored["device_slots"]);
            settings["active_slot_index"] = (long)_activeSlot;
            var export = new JObj
            {
                ["version"] = CurrentVersion,
                ["exported_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.ffffff"),
                ["settings"] = settings,
                ["tray_settings"] = new JObj { ["hide_to_tray"] = _hideToTray },
            };
            Json.SaveAtomic(path, export);
            Status("Settings exported to " + path, Tone.Success);
        }
        catch (Exception e)
        {
            Status("Export failed: " + e.Message, Tone.Error);
        }
    }

    static readonly string[] ExportKeys =
    {
        "auto_start", "start_minimized", "invert_gas", "invert_brake", "pedal_calibration", "steering_axis",
        "user_steering_axes", "user_pedal_calibrations", "square_input", "square_area", "deadzone_enabled", "deadzone",
        "sensitivity_curve", "curve_points", "mouse_mode", "theme_mode", "steering_range", "center_spring", "center_spring_width", "center_spring_ramp",
        "center_spring_ramp_width", "neutral_steering_button", "steering_action_button", "steering_action_max_percent",
        "steering_action_mode", "current_profile", "user_profile_overrides", "user_button_overrides", "user_configured_devices",
    };

    /// <summary>Apply an exported file. Startup options and the selected device stay as they are, as in 4.x.</summary>
    public void ImportSettings(string path)
    {
        try
        {
            if (Json.Parse(System.IO.File.ReadAllText(path)) is not JObj data || data.Obj("settings") is not { } imported)
            {
                Status("Import failed: not a valid TrueAxis settings file", Tone.Error);
                return;
            }
            if (_running) StopMapping();
            var stored = Json.LoadWithBackup(Paths.Settings) as JObj ?? new JObj();
            foreach (var kv in imported)
            {
                if (kv.Key is "auto_start" or "start_minimized" or "current_device_index" or "button_mapping") continue;
                stored[kv.Key] = Json.Clone(kv.Value);
            }
            Json.SaveAtomic(Paths.Settings, stored);
            if (imported.Obj("button_mapping") is { } buttons) Json.SaveAtomic(Paths.Buttons, buttons);

            _initializing = true;
            LoadButtonMapping();
            LoadSettings();
            SyncUiFromSlot(_activeSlot);
            _initializing = false;
            SaveSettings(force: true);
            ReassertHardware(showStatus: false);
            SlotsChanged?.Invoke();
            NotifyAll();
            Status("Settings imported from " + System.IO.Path.GetFileName(path), Tone.Success);
        }
        catch (Exception e)
        {
            _initializing = false;
            Status("Import failed: " + e.Message, Tone.Error);
        }
    }
}
