using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TrueAxis.Core;

namespace TrueAxis.Engine;

public sealed partial class Backend
{
    // Read by the input thread; replaced as a whole by Publish()
    volatile MapConfig _config = new();
    readonly SteerToggle _toggle = new();
    readonly KeyTracker _liveKeys = new();
    VirtualPad? _pad;
    volatile bool _emulating;
    Joy? _runJoy, _runPedals;

    // input-thread scratch buffers
    double[] _axes = Array.Empty<double>();
    bool[] _buttons = Array.Empty<bool>();
    double[] _pedalAxes = Array.Empty<double>();

    public bool VigemInstalled { get; private set; } = true;

    // Queue driver changes in UI order, including rapid stop/start and device switches.
    Task _hiding = Task.CompletedTask;

    internal Task<HidHide.Option> WheelVisibility(HidHide.Option? apply)
    {
        var joy = _joy;
        var running = _running;
        var check = _hiding.ContinueWith(_ => HidHide.Check(joy, apply, running), TaskScheduler.Default);
        _hiding = check;
        return check;
    }

    void SyncHiding(Joy? joy = null)
    {
        _hiding = _hiding.ContinueWith(_ =>
        {
            try { HidHide.Sync(joy); }
            catch (Exception ex)
            {
                Log.Write("[HIDHIDE] " + ex.Message);
                Status(ex is InvalidOperationException ? ex.Message : "Check wheel visibility in Setup.", Tone.Warning);
            }
        }, TaskScheduler.Default);
    }

    public void ToggleMapping()
    {
        if (_running) StopMapping();
        else StartMapping();
    }

    public void StartMapping()
    {
        if (_running) return;
        if (_pedalSetup != null)
        {
            Status("Finish or cancel pedal setup before activating", Tone.Warning);
            return;
        }
        SyncSlotFromUi(_activeSlot);
        Publish();
        if (_joy == null)
        {
            Status("No input device selected", Tone.Error);
            return;
        }
        if (!VirtualPad.DriverAvailable())
        {
            VigemInstalled = false;
            Notify(nameof(VigemInstalled));
            VigemMissing?.Invoke();
            return;
        }
        try
        {
            _pad ??= VirtualPad.Create();
        }
        catch (Exception e)
        {
            Log.Write("[VIGEM] " + e);
            Status("Could not create the virtual controller: " + e.Message, Tone.Error);
            return;
        }

        var slot = _slots[_activeSlot];
        if (slot.CombinedMode && _pedalJoy == null) _pedalJoy = OpenPedals(slot);
        _toggle.Reset();
        _running = true;
        _sessionStart = DateTime.UtcNow;
        _sessionTimer.Start();
        UpdateSessionTime();
        var joy = _joy;
        var pedals = slot.CombinedMode ? _pedalJoy : null;
        InputHub.Instance.Invoke(() =>
        {
            _runJoy = joy;
            _runPedals = pedals;
            _combined = slot.CombinedMode;
            _emulating = true;
        });
        if (joy.Virtual) MouseInput.Instance.SetEmulating(true);
        InputHub.Instance.Active = true;
        SyncHiding(joy);
        Notify(nameof(Running));
        if (joy.Virtual && MousePauseKey != "Not set") Status($"Active: {MousePauseKey} pauses", Tone.Success);
        else Status("Active: Emulating controller", Tone.Success);
        Reassert(pulse: true);
    }

    public void StopMapping() => StopMapping(quiet: false);

    void StopMapping(bool quiet)
    {
        if (!_running) return;
        _running = false;
        SyncHiding();
        MouseInput.Instance.SetEmulating(false);
        InputHub.Instance.Invoke(() =>
        {
            _emulating = false;
#if !COMP
            _macro = null;
#endif
            _runJoy = null;
            _runPedals = null;
            ReleaseOutputs();
        });
#if COMP
        InputHub.Instance.Active = false;
#else
        InputHub.Instance.Active = _recording;
#endif
        _toggle.Reset();
        _sessionStart = null;
        _sessionTimer.Stop();
        UpdateSessionTime();
        if (_pedalSetup == null && _pedalJoy != null) ClosePedals();
#if COMP
        Notify(nameof(Running));
#else
        Notify(nameof(Running), nameof(MacroPlaying));
#endif
        Reassert();
        if (!quiet) Status("Ready to activate", Tone.Muted);
    }

    bool _combined;

    /// <summary>Neutral pad and every held key released. Input thread.</summary>
    void ReleaseOutputs()
    {
        try { _pad?.Release(); }
        catch (Exception e) { Log.Write("[VIGEM] " + e.Message); }
        _liveKeys.ReleaseAll();
#if !COMP
        _macroKeys.ReleaseAll();
#endif
        Keys.ReleaseAll();
    }

    /// <summary>Put outputs in a safe state before the updater takes over or the app exits.</summary>
    public void PrepareExit()
    {
#if !COMP
        _recording = false;
#endif
        try { SaveAll(); }
        catch { }
        if (_running) StopMapping(quiet: true);
        else SyncHiding();
        _hiding.GetAwaiter().GetResult();
        try { _pad?.Dispose(); }
        catch { }
        _pad = null;
    }

    /// <summary>The output step, on the input thread right after every controller was read.</summary>
    void EngineTick()
    {
#if !COMP
        if (_recording) RecordFrame();
#endif
        if (!_emulating || _pad == null) return;
        var joy = _runJoy;
        if (joy == null || !joy.Attached)
        {
            _emulating = false;
            ReleaseOutputs();
            return;
        }
        var c = _config;
        joy.Snapshot(ref _axes, ref _buttons, c);
        double[]? pedals = null;
        if (_combined)
        {
            if (_runPedals is { Attached: true } p)
            {
                p.Snapshot(ref _pedalAxes, ref _buttons2);
                pedals = _pedalAxes;
            }
            else pedals = Array.Empty<double>();
        }

#if COMP
        var state = Mapper.Build(_axes, _buttons, pedals, c, _toggle, null, _liveKeys);
#else
        var suppressed = CheckMacroTriggers(_buttons);
        var state = Mapper.Build(_axes, _buttons, pedals, c, _toggle, suppressed.Count > 0 ? suppressed : null, _liveKeys);
        if (_macro != null) state = StepMacro(c, state);
#endif
        try { _pad.Send(state); }
        catch (Exception e) { Log.Write("[VIGEM] " + e.Message); }
    }

    bool[] _buttons2 = Array.Empty<bool>();

    // ---- live preview (UI thread) ----

    /// <summary>Steer 0..1 (rest 0.5), gas, brake and clutch 0..1 for the Drive tab bars. No curve, as in 4.x.</summary>
    public (double Steer, double Gas, double Brake, double Clutch) Preview()
    {
        if (_joy is not { Attached: true }) return (0.5, 0, 0, 0);
        var (axes, buttons) = Snapshot();
        if (axes.Length == 0) return (0.5, 0, 0, 0);
        var c = _config;
        var map = c.Axes;
        var steer = 0.5;
        if (map[0] < axes.Length) steer = (Mapper.Steer(axes[map[0]] * 2 - 1, buttons, c, _toggle, output: false) + 1) / 2;
        var held = Mapper.Held(buttons, c);
        if (held.Steer != 0) steer = (Mapper.Steer(held.Steer, buttons, c, _toggle, output: false) + 1) / 2;
        double[]? pedals = null;
        if (_slots[_activeSlot].CombinedMode) pedals = _pedalJoy?.Snapshot().Axes ?? Array.Empty<double>();
        return (steer,
            held.Gas ? 1 : Pedals.Value("gas", axes, pedals, c.Pedals, map, c.InvertGas),
            held.Brake ? 1 : Pedals.Value("brake", axes, pedals, c.Pedals, map, c.InvertBrake),
            Pedals.Value("clutch", axes, pedals, c.Pedals, map));
    }

    /// <summary>The window is showing live values (medium tick rate) or hidden (slow).</summary>
    public void SetPreviewVisible(bool visible) => InputHub.Instance.Visible = visible;
}
