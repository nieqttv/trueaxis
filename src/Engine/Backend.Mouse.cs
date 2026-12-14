using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueAxis.Engine;

public sealed partial class Backend
{
    bool _mouseHooked;

    /// <summary>The mouse and keyboard is the selected device.</summary>
    public bool MouseSelected => _joy?.Virtual == true;

    public bool MousePosition => _mouse.Position;
    public double MouseSensitivity => _mouse.Sensitivity;
    public int MouseWindow => _mouse.WindowMs;
    public bool MouseLockCursor => _mouse.LockCursor;
    public bool MouseBlockBound => _mouse.BlockBound;

    /// <summary>The input bound to Pause mouse, or "" when none is.</summary>
    public string MousePauseKey
    {
        get
        {
            var keys = string.Join(", ", _buttonMapping.Where(kv => kv.Value == Profiles.PauseMouse)
                .Select(kv => int.TryParse(kv.Key, out var i) ? MouseInput.Name(i) : kv.Key));
            return keys.Length > 0 ? keys : "Not set";
        }
    }

    /// <summary>Tell the mouse thread which inputs are bound, so it can keep exactly those from other apps.</summary>
    void PublishMouse()
    {
        var m = MouseInput.Instance;
        if (!_mouseHooked)
        {
            _mouseHooked = true;
            m.PausedChanged += paused => Ui(() =>
            {
                if (!_running) return;
                if (paused) Status("Paused: mouse and keyboard pass through", Tone.Warning);
                else Status("Active: Emulating controller", Tone.Success);
            });
        }
        var bound = new bool[MouseInput.ButtonCount];
        var pause = new List<int>();
        var center = new List<int>();
        foreach (var kv in _buttonMapping)
        {
            if (!int.TryParse(kv.Key, out var i) || i < 0 || i >= bound.Length) continue;
            bound[i] = true;
            if (kv.Value == Profiles.PauseMouse) pause.Add(i);
            else if (kv.Value == Profiles.CenterMouse) center.Add(i);
        }
#if !COMP
        foreach (var i in new[] { _neutralButton, _actionButton })
            if (i >= 0 && i < bound.Length) bound[i] = true;
#endif
        foreach (var t in InversionToggles)
            if (t.Button < bound.Length) bound[t.Button] = true;
        m.ButtonConfig = _config;
        m.Bound = bound;
        m.PauseButtons = pause.ToArray();
        m.CenterButtons = center.ToArray();
        Notify(nameof(MousePauseKey));
    }

    void SetMouse(Action<MouseSettings> change, params string[] names)
    {
        var next = _mouse.Clone();
        change(next);
        _mouse = next;
        MouseInput.Instance.Settings = next.Clone();
        Notify(names);
        SaveSettings();
    }

    public void SetMousePosition(bool on)
    {
        if (on == _mouse.Position) return;
        SetMouse(s => s.Position = on, nameof(MousePosition));
        MouseInput.Instance.Center();
    }

    public void SetMouseSensitivity(double v)
    {
        v = Math.Round(Math.Max(0.05, Math.Min(10, v)), 2);
        if (Math.Abs(v - _mouse.Sensitivity) < 1e-9) return;
        SetMouse(s => s.Sensitivity = v, nameof(MouseSensitivity));
    }

    public void SetMouseWindow(int ms)
    {
        ms = Math.Max(4, Math.Min(200, ms));
        if (ms == _mouse.WindowMs) return;
        SetMouse(s => s.WindowMs = ms, nameof(MouseWindow));
    }

    public void SetMouseLockCursor(bool on) => SetMouse(s => s.LockCursor = on, nameof(MouseLockCursor));
    public void SetMouseBlockBound(bool on) => SetMouse(s => s.BlockBound = on, nameof(MouseBlockBound));

    // ---- steering curve ----

    public string CurveName => Curves.Presets.Contains(_curve) || _curve == Curves.Custom ? _curve : "linear";
    public string CurveLabel => Curves.Label(CurveName);

    /// <summary>The curve's points: the custom ones, or the preset as points to start editing from.</summary>
    public List<CurvePoint> CurvePoints => CurveName == Curves.Custom && _curvePoints != null
        ? new List<CurvePoint>(_curvePoints) : Curves.PointsFor(CurveName);

    public double CurveAt(double x) => Curves.Eval(CurveName, _curvePoints, x);

    public void SetCurvePreset(string curve)
    {
        if (curve != Curves.Custom && !Curves.Presets.Contains(curve)) return;
        if (curve == Curves.Custom && _curvePoints == null) _curvePoints = Curves.PointsFor(CurveName);
        _curve = curve;
        Notify(nameof(CurveName), nameof(CurveLabel), nameof(CurvePoints));
        SaveSettings();
    }

    /// <summary>Live while dragging: applies at once, saved a moment later.</summary>
    public void SetCurvePoints(IEnumerable<CurvePoint> points)
    {
        var tidy = Curves.Tidy(points);
        if (tidy == null) return;
        _curvePoints = tidy;
        _curve = Curves.Custom;
        Publish();
        Notify(nameof(CurveName), nameof(CurveLabel), nameof(CurvePoints));
        SaveSettings();
    }

    /// <summary>Steering before the curve, -1..1, for the dot on the curve editor.</summary>
    public double SteerBeforeCurve()
    {
        if (_joy == null) return 0;
        var (axes, buttons) = _joy.Snapshot();
        var c = _config;
        if (c.Axes[0] >= axes.Length) return 0;
        return Math.Max(-1, Math.Min(1, Mapper.BeforeCurve(axes[c.Axes[0]] * 2 - 1, c)));
    }
}
