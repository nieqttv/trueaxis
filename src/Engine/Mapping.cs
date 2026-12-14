using System;
using System.Collections.Generic;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>A calibrated pedal: the axis, its released and fully pressed values, and which device it comes from.</summary>
public sealed class PedalCal
{
    public int Axis;
    public double Rest;
    public double Full;
    public string Source = "main"; // "main" or "pedals" (the second device in combined mode)
    public bool Invert;

    public PedalCal Clone() => (PedalCal)MemberwiseClone();
}

public static class Pedals
{
    public static readonly string[] Names = { "gas", "brake", "clutch" };

    /// <summary>Only usable, finite endpoints survive, exactly like normalize_pedal_calibration in 4.x.</summary>
    public static Dictionary<string, PedalCal> Normalize(object? data)
    {
        var result = new Dictionary<string, PedalCal>();
        if (data is not JObj o) return result;
        foreach (var name in Names)
        {
            if (o[name] is not JObj item) continue;
            if (!item.Has("axis") || !item.Has("rest") || !item.Has("full")) continue;
            var axis = Json.ToInt(item["axis"], -1);
            var rest = Json.ToDouble(item["rest"], double.NaN);
            var full = Json.ToDouble(item["full"], double.NaN);
            var source = item["source"] as string ?? "main";
            if (axis < 0 || (source != "main" && source != "pedals")) continue;
            if (double.IsNaN(rest) || double.IsNaN(full) || rest < 0 || rest > 1 || full < 0 || full > 1) continue;
            if (Math.Abs(full - rest) < 0.15) continue;
            var cal = new PedalCal { Axis = axis, Rest = rest, Full = full, Source = source };
            if (name == "clutch") cal.Invert = item.Bool("invert");
            result[name] = cal;
        }
        return result;
    }

    public static JObj ToJson(Dictionary<string, PedalCal> cal)
    {
        var o = new JObj();
        foreach (var name in Names)
        {
            if (!cal.TryGetValue(name, out var c)) continue;
            var item = new JObj { ["axis"] = (long)c.Axis, ["rest"] = c.Rest, ["full"] = c.Full, ["source"] = c.Source };
            if (name == "clutch") item["invert"] = c.Invert;
            o[name] = item;
        }
        return o;
    }

    public static Dictionary<string, PedalCal> Copy(Dictionary<string, PedalCal> cal)
    {
        var d = new Dictionary<string, PedalCal>();
        foreach (var kv in cal) d[kv.Key] = kv.Value.Clone();
        return d;
    }

    /// <summary>
    /// Pedal output 0..1 from the released/full endpoints. A missing device gives 0; an uncalibrated clutch is off.
    /// <paramref name="pedalAxes"/> is null when the slot has no separate pedal device.
    /// </summary>
    public static double Value(string name, double[]? mainAxes, double[]? pedalAxes, Dictionary<string, PedalCal> cal, int[] axesMap, bool invert = false)
    {
        cal.TryGetValue(name, out var item);
        double[]? axes;
        int axis;
        if (item != null)
        {
            axes = item.Source == "pedals" ? pedalAxes : mainAxes;
            axis = item.Axis;
        }
        else
        {
            if (name == "clutch") return 0;
            axes = pedalAxes ?? mainAxes;
            axis = axesMap[name == "gas" ? 1 : 2];
        }
        if (axes == null || axis < 0 || axis >= axes.Length) return 0;
        var v = axes[axis];
        if (item != null)
        {
            v = (v - item.Rest) / (item.Full - item.Rest);
            invert = invert != item.Invert;
        }
        v = Math.Max(0, Math.Min(1, v));
        return invert ? 1 - v : v;
    }
}

public sealed record InversionToggle(int Target, int Button, bool Closed)
{
    internal bool? Down;
    internal volatile bool Flipped;
}

/// <summary>Everything the output step needs for one slot, frozen so the input thread never sees a half-made change.</summary>
public sealed class MapConfig
{
    public int[] Axes = { 0, 2, 3 };
    public int[] InvertedButtons = Array.Empty<int>();
    public InversionToggle[] InversionToggles = Array.Empty<InversionToggle>();
    public double SteeringScale = 1;

    public bool IsInverted(int index)
    {
        var inverted = Array.IndexOf(InvertedButtons, index) >= 0;
        foreach (var t in InversionToggles)
            if (t.Target == index) return inverted != t.Flipped;
        return inverted;
    }

    public void ApplyButtonInversion(bool[] buttons)
    {
        foreach (var i in InvertedButtons)
            if ((uint)i < (uint)buttons.Length) buttons[i] = !buttons[i];
        foreach (var t in InversionToggles)
            if (t.Flipped && (uint)t.Target < (uint)buttons.Length) buttons[t.Target] = !buttons[t.Target];
    }

    public bool DeadzoneEnabled;
    public double Deadzone;
    public bool Square;
    public double SquareArea = 0.5;
    public string Curve = "linear";
    /// <summary>The steering curve sampled over 0..1, so the output step never evaluates the spline.</summary>
    public double[] CurveLut = Curves.Lut("linear", null);
    public bool InvertGas, InvertBrake;
    public Dictionary<string, PedalCal> Pedals = new();
#if !COMP
    public int NeutralButton = -1;
    public int ActionButton = -1;
    public int ActionMaxPercent;
    public string ActionMode = "hold";
#endif
    public ButtonOut[] Buttons = Array.Empty<ButtonOut>();
    public Dictionary<string, string> ButtonNames = new();

    public readonly struct ButtonOut
    {
        public readonly int Index;
        public readonly ushort XboxBit;
        public readonly ushort Key;
        public readonly Profiles.Special Special;

        public ButtonOut(int index, ushort bit, ushort key, Profiles.Special special = Profiles.Special.None)
        {
            Index = index;
            XboxBit = bit;
            Key = key;
            Special = special;
        }
    }

    public static ButtonOut[] BuildButtons(Dictionary<string, string> mapping)
    {
        var list = new List<ButtonOut>();
        foreach (var kv in mapping)
        {
            if (!int.TryParse(kv.Key, out var idx) || idx < 0) continue;
            if (Profiles.XboxBits.TryGetValue(kv.Value, out var bit)) list.Add(new ButtonOut(idx, bit, 0));
            else if (Profiles.KeyCodes.TryGetValue(kv.Value, out var vk)) list.Add(new ButtonOut(idx, 0, vk));
            else if (Profiles.Specials.TryGetValue(kv.Value, out var special)) list.Add(new ButtonOut(idx, 0, 0, special));
        }
        return list.ToArray();
    }
}

/// <summary>The toggle state of the steering limit button for one running slot.</summary>
public sealed class SteerToggle
{
    public bool Active;
    public bool LastPressed;

    public void Reset() => Active = LastPressed = false;
}

public static class Mapper
{
    public static double Deadzone(double v, MapConfig c)
    {
        if (!c.DeadzoneEnabled) return v;
        if (Math.Abs(v) < c.Deadzone) return 0;
        if (c.Deadzone > 0 && c.Deadzone < 1) return Math.Sign(v) * ((Math.Abs(v) - c.Deadzone) / (1 - c.Deadzone));
        return v;
    }

    /// <summary>Linear inside the square area, full lock beyond it.</summary>
    public static double Square(double v, MapConfig c)
    {
        if (!c.Square) return v;
        var n = Math.Abs(v);
        var area = c.SquareArea;
        var scaled = area <= 0 ? (n > 0 ? 1 : 0) : n <= area ? n / area : 1;
        return v >= 0 ? scaled : -scaled;
    }

    /// <summary>The steering curve, mirrored for the other side. No input stays no output.</summary>
    public static double Curve(double v, double[] lut)
    {
        var x = Math.Min(1, Math.Abs(v));
        if (x == 0) return 0;
        var f = x * (lut.Length - 1);
        var i = Math.Min((int)f, lut.Length - 2);
        var r = lut[i] + (lut[i + 1] - lut[i]) * (f - i);
        return v >= 0 ? r : -r;
    }

    /// <summary>Buttons held on the trigger and full-lock outputs. Steer is -1, 0 or 1; both sides together cancel out.</summary>
    public static (bool Gas, bool Brake, int Steer) Held(bool[] buttons, MapConfig c, HashSet<int>? suppressed = null)
    {
        bool gas = false, brake = false, left = false, right = false;
        foreach (var b in c.Buttons)
        {
            if (b.Special == Profiles.Special.None || b.Index >= buttons.Length || !buttons[b.Index]) continue;
            if (suppressed != null && suppressed.Contains(b.Index)) continue;
            switch (b.Special)
            {
                case Profiles.Special.RightTrigger: gas = true; break;
                case Profiles.Special.LeftTrigger: brake = true; break;
                case Profiles.Special.SteerLeft: left = true; break;
                case Profiles.Special.SteerRight: right = true; break;
            }
        }
        return (gas, brake, (right ? 1 : 0) - (left ? 1 : 0));
    }

#if !COMP
    static bool Pressed(bool[] buttons, int index) => index >= 0 && index < buttons.Length && buttons[index];

    /// <summary>Clamp steering while the steering limit button is held (or toggled on).</summary>
    public static double Limit(double v, bool[] buttons, MapConfig c, SteerToggle t, bool updateToggle)
    {
        if (c.ActionButton < 0) return v;
        var limit = Math.Max(0, Math.Min(1, c.ActionMaxPercent / 100.0));
        var pressed = Pressed(buttons, c.ActionButton);
        bool active;
        if (c.ActionMode == "toggle")
        {
            if (updateToggle)
            {
                if (pressed && !t.LastPressed) t.Active = !t.Active;
                t.LastPressed = pressed;
            }
            active = t.Active;
        }
        else active = pressed;
        return active ? Math.Max(-limit, Math.Min(limit, v)) : v;
    }
#endif

    public static double BeforeCurve(double raw, MapConfig c) =>
        Square(Deadzone(Math.Max(-1, Math.Min(1, raw * c.SteeringScale)), c), c);

    /// <summary>Steering output -1..1. The preview leaves out the sensitivity curve, as 4.x did.</summary>
    public static double Steer(double raw, bool[] buttons, MapConfig c, SteerToggle t, bool output)
    {
        var s = BeforeCurve(raw, c);
        if (output) s = Curve(s, c.CurveLut);
        s = Math.Max(-1, Math.Min(1, s));
#if COMP
        return s;
#else
        if (Pressed(buttons, c.NeutralButton)) return 0;
        return Limit(s, buttons, c, t, updateToggle: output);
#endif
    }

    /// <summary>
    /// The full virtual controller report for one slot. Buttons in <paramref name="suppressed"/> (held for a macro
    /// trigger) are left out; keys mapped to buttons are reported through <paramref name="keys"/>.
    /// </summary>
    public static PadState Build(double[] axes, bool[] buttons, double[]? pedalAxes, MapConfig c, SteerToggle t,
        HashSet<int>? suppressed, KeyTracker? keys)
    {
        var s = new PadState();
        var a = c.Axes;
        var held = Held(buttons, c, suppressed);
        var steer = 0.0;
        if (a[0] < axes.Length) steer = Steer(axes[a[0]] * 2 - 1, buttons, c, t, output: true);
#if COMP
        if (held.Steer != 0) steer = held.Steer;
#else
        if (held.Steer != 0) steer = Limit(Pressed(buttons, c.NeutralButton) ? 0 : held.Steer, buttons, c, t, updateToggle: false);
#endif
        s.LeftX = (short)(int)(steer * 32767);
        var gas = held.Gas ? 1 : Pedals.Value("gas", axes, pedalAxes, c.Pedals, a, c.InvertGas);
        var brake = held.Brake ? 1 : Pedals.Value("brake", axes, pedalAxes, c.Pedals, a, c.InvertBrake);
        s.RightTrigger = (byte)(int)(255 * gas);
        s.LeftTrigger = (byte)(int)(255 * brake);
        s.RightY = (short)(int)(32767 * Pedals.Value("clutch", axes, pedalAxes, c.Pedals, a));

        foreach (var b in c.Buttons)
        {
            if (b.Index >= buttons.Length || b.Special != Profiles.Special.None) continue;
            var down = buttons[b.Index] && (suppressed == null || !suppressed.Contains(b.Index));
            if (b.XboxBit != 0)
            {
                if (down) s.Buttons |= b.XboxBit;
            }
            else keys?.Set(b.Index, b.Key, down);
        }
        return s;
    }
}

/// <summary>Presses and releases mapped keys only on changes, so a held button holds the key once.</summary>
public sealed class KeyTracker
{
    readonly HashSet<long> _down = new();

    public void Set(int button, ushort vk, bool down)
    {
        var id = ((long)button << 16) | vk;
        if (down)
        {
            if (_down.Add(id)) Keys.Press(vk);
        }
        else if (_down.Remove(id)) Keys.Release(vk);
    }

    public void ReleaseAll()
    {
        foreach (var id in _down) Keys.Release((ushort)(id & 0xffff));
        _down.Clear();
    }
}
