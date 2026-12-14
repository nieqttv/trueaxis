using System;
using System.Collections.Generic;
using System.Linq;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>A saved device configuration. The active slot is the one the window edits and Activate runs.</summary>
public sealed class DeviceSlot
{
    public int SlotId;
    public string DeviceName = "";
    public int DeviceIndex = -1;
    public string Profile = Profiles.Default;
    public Dictionary<string, string> ButtonMapping = new();
    public Dictionary<string, int[]> InvertedButtons = new();
    public Dictionary<string, InversionToggle[]> InversionToggles = new();
    public bool InvertGas, InvertBrake;
    public Dictionary<string, PedalCal> PedalCalibration = new();
    public int SteeringAxis = -1;
    public bool SquareInput;
    public double SquareArea = 0.5;
    public bool DeadzoneEnabled;
    public double Deadzone;
    public string SensitivityCurve = "linear";
    public List<CurvePoint>? CurvePoints;
    public int SteeringRange = 900;
    public double CenterSpring;
    public double CenterSpringWidth = 0.05;
    public double CenterSpringRampWidth = 5.0;
#if !COMP
    public int NeutralSteeringButton = -1;
    public int SteeringActionButton = -1;
    public int SteeringActionMaxPercent;
    public string SteeringActionMode = "hold";
#endif
    public bool CombinedMode;
    public string CombinedPedalDeviceName = "";

    public DeviceSlot(int id) { SlotId = id; }

    public JObj ToJson() => new()
    {
        ["device_name"] = DeviceName,
        ["device_index"] = (long)DeviceIndex,
        ["profile"] = Profile,
        ["button_mapping"] = Backend.MapToJson(ButtonMapping),
        ["inverted_buttons"] = InvertedButtons.Aggregate(new JObj(), (o, pair) =>
        {
            o[pair.Key] = pair.Value.Select(i => (object?)(long)i).ToList();
            return o;
        }),
        ["inversion_toggles"] = InversionToggles.Aggregate(new JObj(), (o, pair) =>
        {
            o[pair.Key] = pair.Value.Select(t => (object?)new JObj
            {
                ["target"] = (long)t.Target, ["button"] = (long)t.Button, ["closed"] = t.Closed,
            }).ToList();
            return o;
        }),
        ["invert_gas"] = InvertGas,
        ["invert_brake"] = InvertBrake,
        ["pedal_calibration"] = Pedals.ToJson(PedalCalibration),
        ["steering_axis"] = (long)SteeringAxis,
        ["square_input"] = SquareInput,
        ["square_area"] = SquareArea,
        ["deadzone_enabled"] = DeadzoneEnabled,
        ["deadzone"] = Deadzone,
        ["sensitivity_curve"] = SensitivityCurve,
        ["curve_points"] = CurvePoints == null ? null : Curves.ToJson(CurvePoints),
        ["steering_range"] = (long)SteeringRange,
        ["center_spring"] = CenterSpring,
        ["center_spring_width"] = CenterSpringWidth,
        ["center_spring_ramp"] = false,
        ["center_spring_ramp_width"] = CenterSpringRampWidth,
#if !COMP
        ["neutral_steering_button"] = (long)NeutralSteeringButton,
        ["steering_action_button"] = (long)SteeringActionButton,
        ["steering_action_max_percent"] = (long)SteeringActionMaxPercent,
        ["steering_action_mode"] = SteeringActionMode,
#endif
        ["combined_mode"] = CombinedMode,
        ["combined_pedal_device_name"] = CombinedPedalDeviceName,
    };

    public static DeviceSlot FromJson(int id, JObj d)
    {
#if !COMP
        var mode = d.Str("steering_action_mode", "hold").ToLowerInvariant();
#endif
        return new DeviceSlot(id)
        {
            DeviceName = d.Str("device_name"),
            DeviceIndex = d.Int("device_index", -1),
            Profile = d.Str("profile", Profiles.Default),
            ButtonMapping = Backend.MapFromJson(d.Obj("button_mapping")),
            InvertedButtons = (d.Obj("inverted_buttons") ?? new JObj()).Where(kv => kv.Value is List<object?>)
                .ToDictionary(kv => kv.Key, kv => ((List<object?>)kv.Value!).Select(v => Json.ToInt(v, -1)).Where(i => i >= 0).Distinct().ToArray()),
            InversionToggles = (d.Obj("inversion_toggles") ?? new JObj()).Where(kv => kv.Value is List<object?>)
                .ToDictionary(kv => kv.Key, kv => ((List<object?>)kv.Value!).OfType<JObj>()
                    .Select(t => new InversionToggle(t.Int("target", -1), t.Int("button", -1), t.Bool("closed")))
                    .Where(t => t.Target >= 0 && t.Button >= 0).GroupBy(t => t.Target).Select(g => g.Last()).ToArray()),
            InvertGas = d.Bool("invert_gas"),
            InvertBrake = d.Bool("invert_brake"),
            PedalCalibration = Pedals.Normalize(d["pedal_calibration"]),
            SteeringAxis = Math.Max(-1, d.Int("steering_axis", -1)),
            SquareInput = d.Bool("square_input"),
            SquareArea = d.Num("square_area", 0.5),
            DeadzoneEnabled = d.Bool("deadzone_enabled"),
            Deadzone = d.Num("deadzone"),
            SensitivityCurve = d.Str("sensitivity_curve", "linear"),
            CurvePoints = Curves.Normalize(d["curve_points"]),
            SteeringRange = d.Int("steering_range", 900),
            CenterSpring = d.Num("center_spring"),
            CenterSpringWidth = d.Num("center_spring_width", 0.05),
            CenterSpringRampWidth = d.Num("center_spring_ramp_width", 5.0),
#if !COMP
            NeutralSteeringButton = Backend.ButtonSetting(d["neutral_steering_button"]),
            SteeringActionButton = Backend.ButtonSetting(d["steering_action_button"]),
            SteeringActionMaxPercent = Math.Max(0, Math.Min(100, d.Int("steering_action_max_percent"))),
            SteeringActionMode = mode is "hold" or "toggle" ? mode : "hold",
#endif
            CombinedMode = d.Bool("combined_mode"),
            CombinedPedalDeviceName = d.Str("combined_pedal_device_name"),
        };
    }
}
