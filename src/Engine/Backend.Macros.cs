using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>A macro as the Macros sheet lists it.</summary>
public sealed record MacroInfo(string Name, double Duration, int Frames, string Created, IReadOnlyList<string> Triggers,
    string Type, string Outputs, string Unmapped);

/// <summary>One step of a custom macro.</summary>
public sealed record MacroAction(string Type, int[] Buttons, int Duration);

public sealed partial class Backend
{
    // UI-thread data, saved as trueaxis_macros.json schema 2
    JObj _macros = new();
    JObj _triggers = new();
    bool _macrosLoadFailed;

    /// <summary>Immutable view for the input thread.</summary>
    sealed class MacroTable
    {
        public readonly (string Combo, string Name, int[] Buttons)[] Triggers;
        public readonly Dictionary<string, JObj> Macros;

        public MacroTable((string, string, int[])[] triggers, Dictionary<string, JObj> macros)
        {
            Triggers = triggers;
            Macros = macros;
        }
    }

    volatile MacroTable _table = new(Array.Empty<(string, string, int[])>(), new());

    // ---- load / save ----

    static int DurationMs(object? v) => Math.Max(0, Math.Min(300000, Json.ToInt(v is string s && double.TryParse(s, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : v)));

    static JObj? NormalizeAction(object? action)
    {
        if (action is not JObj a) return null;
        var type = (a["type"] as string ?? "").Trim().ToLowerInvariant();
        if (type is not ("hold" or "tap" or "press" or "release" or "wait")) return null;
        var n = new JObj { ["type"] = type };
        if (type != "wait")
        {
            var buttons = new List<object?>();
            if (a.Arr("buttons") is { } list)
                foreach (var b in list)
                {
                    var i = Json.ToInt(b, int.MinValue);
                    if (i != int.MinValue && !(b is string s && !int.TryParse(s, out _))) buttons.Add((long)i);
                }
            if (buttons.Count == 0) return null;
            n["buttons"] = buttons;
        }
        if (type is "wait" or "hold" or "tap") n["duration"] = (long)DurationMs(a.Has("duration_ms") ? a["duration_ms"] : a["duration"]);
        return n;
    }

    static string NormalizeCombo(string? combo)
    {
        var buttons = new SortedSet<int>();
        foreach (var part in (combo ?? "").Split('+'))
        {
            var p = part.Trim();
            if (p.Length > 0 && p.All(char.IsDigit) && int.TryParse(p, out var i)) buttons.Add(i);
        }
        return string.Join("+", buttons);
    }

    static (JObj Macros, JObj Triggers) NormalizePayload(object? payload)
    {
        var p = payload as JObj ?? new JObj();
        var macros = new JObj();
        if (p.Obj("macros") is { } raw)
            foreach (var kv in raw)
            {
                var name = kv.Key.Trim();
                if (name.Length == 0 || kv.Value is not JObj m) continue;
                if (m.Has("actions"))
                {
                    var actions = new List<object?>();
                    long total = 0;
                    foreach (var a in m.Arr("actions") ?? new List<object?>())
                    {
                        var n = NormalizeAction(a);
                        if (n == null) continue;
                        actions.Add(n);
                        if (n.Str("type") is "wait" or "hold" or "tap") total += n.Int("duration");
                    }
                    if (actions.Count == 0) continue;
                    macros[name] = new JObj
                    {
                        ["actions"] = actions,
                        ["duration"] = total / 1000.0,
                        ["created"] = m["created"] ?? "Unknown",
                        ["type"] = "custom",
                    };
                    continue;
                }
                if (m["data"] is not List<object?> data) continue;
                var rec = new JObj
                {
                    ["data"] = data,
                    ["duration"] = m.Num("duration"),
                    ["created"] = m["created"] ?? "Unknown",
                    ["type"] = "recorded",
                };
                if (m.Obj("button_mapping") is { } bm)
                {
                    var clean = new JObj();
                    foreach (var b in bm)
                        if (b.Key.Length > 0 && b.Key.All(char.IsDigit) && b.Value is string) clean[b.Key] = b.Value;
                    rec["button_mapping"] = clean;
                }
                rec["device"] = m["device"] is string dev ? dev : m["device"] == null ? "" : Convert.ToString(m["device"], System.Globalization.CultureInfo.InvariantCulture);
                macros[name] = rec;
            }

        var triggers = new JObj();
        if (p.Obj("triggers") is { } rt)
            foreach (var kv in rt)
            {
                var name = (kv.Value as string ?? "").Trim();
                if (!macros.Has(name)) continue;
                var combo = NormalizeCombo(kv.Key);
                if (combo.Length > 0) triggers[combo] = name;
            }
        return (macros, triggers);
    }

    void LoadMacros()
    {
        try
        {
            var raw = Json.LoadWithBackup(Paths.Macros);
            // A file that exists but cannot be read is never treated as "no macros"
            var readFailed = raw == null && File.Exists(Paths.Macros);
            _macrosLoadFailed = readFailed;
            var migrated = raw is JObj r && Json.ToInt(r["schema_version"]) == 2;
            var (macros, triggers) = NormalizePayload(raw);
            var changed = !migrated;
            if (!migrated)
            {
                // One-time merge of the old file locations
                foreach (var legacy in new[]
                {
                    Path.Combine(Paths.SelfDir, "trueaxis_macros.json"),
                    Path.Combine(Paths.Documents, "trueaxis_macros.json"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "trueaxis_macros.json"),
                })
                {
                    if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(Paths.Macros), StringComparison.OrdinalIgnoreCase) || !File.Exists(legacy)) continue;
                    var (lm, lt) = NormalizePayload(Json.LoadWithBackup(legacy));
                    foreach (var kv in lm)
                        if (!macros.Has(kv.Key)) macros[kv.Key] = kv.Value;
                    foreach (var kv in lt)
                        if (!triggers.Has(kv.Key) && kv.Value is string n && macros.Has(n)) triggers[kv.Key] = n;
                }
            }
            _macros = macros;
            _triggers = triggers;
            if (changed && !readFailed) SaveMacros();
        }
        catch (Exception e)
        {
            Log.Write("Error loading macros: " + e.Message);
            _macros = new JObj();
            _triggers = new JObj();
            _macrosLoadFailed = true;
        }
        PublishMacros();
    }

    void SaveMacros()
    {
        if (ReadOnly) return;
        if (_macrosLoadFailed && _macros.Count == 0 && _triggers.Count == 0) return;
        _macrosLoadFailed = false;
        try
        {
            Json.SaveAtomic(Paths.Macros, new JObj { ["schema_version"] = 2L, ["macros"] = _macros, ["triggers"] = _triggers });
        }
        catch (Exception e)
        {
            Log.Write("Error saving macros: " + e.Message);
        }
    }

    void PublishMacros()
    {
        var triggers = new List<(string, string, int[])>();
        foreach (var kv in _triggers)
            if (kv.Value is string name && _macros.Has(name))
                triggers.Add((kv.Key, name, kv.Key.Split('+').Where(s => s.Length > 0).Select(int.Parse).ToArray()));
        var macros = new Dictionary<string, JObj>();
        foreach (var kv in _macros)
            if (kv.Value is JObj m) macros[kv.Key] = m;
        _table = new MacroTable(triggers.ToArray(), macros);
        MacrosChanged?.Invoke();
    }

    void MacrosEdited()
    {
        SaveMacros();
        PublishMacros();
    }

    // ---- list ----

    static (string Outputs, string Unmapped) OutputSummary(IEnumerable<int> indices, IReadOnlyDictionary<string, string> mapping)
    {
        var set = indices.Distinct().OrderBy(i => i).ToList();
        string Get(int i) => mapping.TryGetValue(i.ToString(), out var m) ? m : "";
        var outputs = set.Select(Get).Where(m => m.Length > 0 && m != Profiles.Disabled).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToList();
        var unmapped = set.Where(i => Get(i) is "" or Profiles.Disabled).Select(i => i.ToString());
        return (outputs.Count > 0 ? string.Join(", ", outputs) : "No button output", string.Join(", ", unmapped));
    }

    public List<MacroInfo> MacroList()
    {
        var list = new List<MacroInfo>();
        foreach (var kv in _macros)
        {
            if (kv.Value is not JObj m) continue;
            var triggers = _triggers.Where(t => t.Value as string == kv.Key).Select(t => t.Key).ToList();
            IEnumerable<int> indices;
            int frames;
            if (m.Arr("actions") is { } actions)
            {
                frames = actions.Count;
                indices = actions.OfType<JObj>().SelectMany(a => a.Arr("buttons") ?? new List<object?>()).Select(b => Json.ToInt(b));
            }
            else
            {
                var data = m.Arr("data") ?? new List<object?>();
                frames = data.Count;
                indices = data.OfType<JObj>().SelectMany(f => (f.Arr("buttons") ?? new List<object?>()).Select((p, i) => Json.ToBool(p) ? i : -1)).Where(i => i >= 0);
            }
            var mapping = m.Obj("button_mapping") is { } bm ? MapFromJson(bm) : _buttonMapping;
            var (outputs, unmapped) = OutputSummary(indices, mapping);
            list.Add(new MacroInfo(kv.Key, Math.Round(m.Num("duration"), 2), frames, Convert.ToString(m["created"] ?? "Unknown", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                triggers, m.Str("type", "recorded"), outputs, unmapped));
        }
        return list;
    }

    public bool HasMacro(string name) => _macros.Has(name);

    // ---- edit ----

    public void DeleteMacro(string name)
    {
        if (!_macros.Has(name)) return;
        _macros.Remove(name);
        foreach (var k in _triggers.Where(t => t.Value as string == name).Select(t => t.Key).ToList()) _triggers.Remove(k);
        MacrosEdited();
        Status($"Macro '{name}' deleted", Tone.Muted);
    }

    public void SetMacroTrigger(string combo, string macro)
    {
        combo = NormalizeCombo(combo);
        macro = (macro ?? "").Trim();
        if (combo.Length == 0)
        {
            Status("Press a button combo first", Tone.Error);
            return;
        }
        if (macro.Length == 0)
        {
            if (_triggers.Remove(combo))
            {
                MacrosEdited();
                Status($"Trigger {combo} cleared", Tone.Muted);
            }
            return;
        }
        if (!_macros.Has(macro))
        {
            Status($"Macro '{macro}' not found", Tone.Error);
            return;
        }
        foreach (var k in _triggers.Where(t => t.Value as string == macro && t.Key != combo).Select(t => t.Key).ToList()) _triggers.Remove(k);
        _triggers[combo] = macro;
        MacrosEdited();
        Status($"Trigger {combo} -> '{macro}'", Tone.Success);
    }

    public void ClearMacroTriggers(string macro)
    {
        var removed = _triggers.Where(t => t.Value as string == macro).Select(t => t.Key).ToList();
        foreach (var k in removed) _triggers.Remove(k);
        MacrosEdited();
        Status(removed.Count > 0 ? $"Cleared triggers for '{macro}'" : $"No triggers set for '{macro}'", Tone.Muted);
    }

    public bool CreateCustomMacro(string name, IReadOnlyList<MacroAction> actions)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0)
        {
            Status("Macro name is required", Tone.Error);
            return false;
        }
        if (actions.Count == 0)
        {
            Status("Add at least one macro action", Tone.Error);
            return false;
        }
        var list = new List<object?>();
        long total = 0;
        foreach (var a in actions)
        {
            var raw = new JObj { ["type"] = a.Type, ["buttons"] = a.Buttons.Select(b => (object?)(long)b).ToList(), ["duration"] = (long)a.Duration };
            var n = NormalizeAction(raw);
            if (n == null)
            {
                Status("Invalid macro action", Tone.Error);
                return false;
            }
            if (n.Str("type") is "wait" or "hold" or "tap") total += n.Int("duration");
            list.Add(n);
        }
        _macros[name] = new JObj
        {
            ["actions"] = list,
            ["duration"] = total / 1000.0,
            ["created"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["type"] = "custom",
        };
        MacrosEdited();
        Status($"Custom macro '{name}' created", Tone.Success);
        return true;
    }

    // ---- recording (frames are taken on the input thread) ----

    volatile bool _recording;
    readonly object _recordGate = new();
    List<object?> _recordData = new();
    readonly HashSet<int> _recordSeen = new();
    Dictionary<string, string> _recordMapping = new();
    string _recordName = "", _recordDevice = "";
    Joy? _recordJoy, _recordPedals;
    readonly Stopwatch _recordClock = new();
    double _lastFrameTime;
    bool[] _lastFrameButtons = Array.Empty<bool>();

    public bool MacroRecording => _recording;

    public void StartMacroRecording(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) { Status("Macro name is required", Tone.Error); return; }
        if (_macro != null) { Status("Cannot record while a macro is playing", Tone.Error); return; }
        if (_recording) { Status("A macro is already recording", Tone.Error); return; }
        if (_joy == null) { Status("Select an input device before recording", Tone.Error); return; }

        var joy = _joy;
        var pedals = _slots[_activeSlot].CombinedMode ? _pedalJoy : null;
        InputHub.Instance.Invoke(() =>
        {
            lock (_recordGate)
            {
                _recordName = name;
                _recordData = new List<object?>();
                _recordSeen.Clear();
                _recordMapping = new Dictionary<string, string>(_buttonMapping);
                _recordDevice = joy.Name.Length > 0 ? joy.Name : "Selected controller";
                _recordJoy = joy;
                _recordPedals = pedals;
                _lastFrameButtons = Array.Empty<bool>();
                _lastFrameTime = 0;
                _recordClock.Restart();
                _recording = true;
            }
        });
        InputHub.Instance.Active = true;
        Notify(nameof(MacroRecording));
        Status($"Recording macro '{name}'...", Tone.Warning);
    }

    void RecordFrame()
    {
        var joy = _recordJoy;
        if (joy is not { Attached: true }) return;
        var (axes, buttons) = joy.Snapshot(_config);
        var elapsed = _recordClock.Elapsed.TotalSeconds;
        lock (_recordGate)
        {
            if (!_recording) return;
            if (_recordData.Count > 0 && buttons.SequenceEqual(_lastFrameButtons) && elapsed - _lastFrameTime < 0.05) return;
            var frame = new JObj
            {
                ["time"] = elapsed,
                ["axes"] = axes.Select(a => (object?)a).ToList(),
                ["pedal_axes"] = _recordPedals == null ? null : _recordPedals.Snapshot().Axes.Select(a => (object?)a).ToList(),
                ["buttons"] = buttons.Select(b => (object?)b).ToList(),
            };
            _recordData.Add(frame);
            _lastFrameButtons = buttons;
            _lastFrameTime = elapsed;
            for (var i = 0; i < buttons.Length; i++)
                if (buttons[i]) _recordSeen.Add(i);
        }
    }

    /// <summary>Live feedback for the Record row.</summary>
    public (string Outputs, string Unmapped, string Held, string Device, int Frames, double Seconds) RecordingStatus()
    {
        lock (_recordGate)
        {
            var (outputs, unmapped) = OutputSummary(_recordSeen, _recordMapping);
            var held = new List<string>();
            for (var i = 0; i < _lastFrameButtons.Length; i++)
                if (_lastFrameButtons[i]) held.Add($"Btn {i}: {(_recordMapping.TryGetValue(i.ToString(), out var m) ? m : "Unmapped")}");
            return (outputs, unmapped, held.Count > 0 ? string.Join(", ", held) : "None", _recordDevice, _recordData.Count, Math.Round(_lastFrameTime, 1));
        }
    }

    public void StopMacroRecording()
    {
        if (!_recording) return;
        List<object?> data;
        lock (_recordGate)
        {
            _recording = false;
            data = _recordData;
            _recordData = new List<object?>();
            _recordJoy = _recordPedals = null;
        }
        InputHub.Instance.Active = _running;
        Notify(nameof(MacroRecording));
        var hasInput = data.OfType<JObj>().Any(f => f.Arr("axes") is { Count: > 0 } || f.Arr("buttons") is { Count: > 0 });
        if (data.Count > 0 && hasInput)
        {
            _macros[_recordName] = new JObj
            {
                ["data"] = data,
                ["button_mapping"] = MapToJson(_recordMapping),
                ["device"] = _recordDevice,
                ["duration"] = ((JObj)data[data.Count - 1]!).Num("time"),
                ["created"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["type"] = "recorded",
            };
            MacrosEdited();
            Status($"Macro '{_recordName}' saved ({data.Count} frames)", Tone.Success);
        }
        else Status("Recording cancelled: no input data", Tone.Error);
        _recordName = "";
    }

    // ---- playback (input thread state machine) ----

    sealed class MacroRun
    {
        public string Name = "";
        public JObj Macro = null!;
        public List<object?> Items = null!;
        public bool Custom;
        public Dictionary<string, string> Mapping = null!;
        public MapConfig.ButtonOut[] Outputs = null!;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public int Index;
        public bool InStep;
        public double StepEnd;
        public ushort Bits;
        public readonly HashSet<int> Down = new();
        public PadState Axes;
    }

    volatile MacroRun? _macro;
    readonly KeyTracker _macroKeys = new();
    readonly HashSet<int> _triggerButtons = new();
    readonly HashSet<string> _activeCombos = new();
    readonly HashSet<int> _pressedNow = new();
    static readonly HashSet<int> NoButtons = new();

    public bool MacroPlaying => _macro != null;

    public void PlayMacro(string name)
    {
        if (!_macros.Has(name)) { Status($"Macro '{name}' not found", Tone.Error); return; }
        if (_recording) { Status("Stop recording before playing a macro", Tone.Error); return; }
        if (!_running) { Status("Start emulation before playing macros", Tone.Error); return; }
        InputHub.Instance.Invoke(() => StartMacro(name));
    }

    public void StopMacroPlayback()
    {
        if (_macro == null) return;
        InputHub.Instance.Invoke(() =>
        {
            if (_macro is not { } run) return;
            foreach (var i in run.Down.ToList()) SetMacroButton(run, i, false);
            _macro = null;
        });
        Ui(() => Notify(nameof(MacroPlaying)));
        Status("Macro playback stopped", Tone.Muted);
    }

    /// <summary>Input thread.</summary>
    void StartMacro(string name)
    {
        if (_macro != null)
        {
            Status("A macro is already playing", Tone.Error);
            return;
        }
        if (!_table.Macros.TryGetValue(name, out var m)) return;
        var mapping = m.Obj("button_mapping") is { } bm ? MapFromJson(bm) : _config.ButtonNames;
        var run = new MacroRun
        {
            Name = name,
            Macro = m,
            Custom = m.Has("actions"),
            Mapping = mapping,
            Outputs = MapConfig.BuildButtons(mapping),
        };
        run.Items = run.Custom ? m.Arr("actions") ?? new List<object?>() : m.Arr("data") ?? new List<object?>();
        _macro = run;
        Ui(() => Notify(nameof(MacroPlaying)));
        Status($"Playing macro '{name}'...", Tone.Muted);
    }

    /// <summary>Consume trigger buttons until release and start one macro per press, as 4.x did. Input thread.</summary>
    HashSet<int> CheckMacroTriggers(bool[] buttons)
    {
        var t = _table;
        if (t.Triggers.Length == 0 && _triggerButtons.Count == 0) return NoButtons;
        _pressedNow.Clear();
        for (var i = 0; i < buttons.Length; i++)
            if (buttons[i]) _pressedNow.Add(i);
        _triggerButtons.IntersectWith(_pressedNow);
        (string Combo, string Name, int[] Buttons)? best = null;
        var matched = new List<string>();
        foreach (var tr in t.Triggers)
        {
            if (tr.Buttons.Length > 0 && tr.Buttons.All(_pressedNow.Contains))
            {
                matched.Add(tr.Combo);
                if (best == null || tr.Buttons.Length > best.Value.Buttons.Length
                    || (tr.Buttons.Length == best.Value.Buttons.Length && tr.Combo.Length > best.Value.Combo.Length)) best = tr;
            }
            else _activeCombos.Remove(tr.Combo);
        }
        if (_emulating && _macro == null && !_recording && best is { } b && !_activeCombos.Contains(b.Combo))
        {
            foreach (var c in matched) _activeCombos.Add(c);
            foreach (var i in b.Buttons) _triggerButtons.Add(i);
            StartMacro(b.Name);
        }
        return _triggerButtons;
    }

    void SetMacroButton(MacroRun run, int index, bool down)
    {
        foreach (var o in run.Outputs)
        {
            if (o.Index != index) continue;
            if (o.XboxBit != 0)
            {
                if (down) run.Bits |= o.XboxBit;
                else run.Bits &= (ushort)~o.XboxBit;
            }
            else _macroKeys.Set(index, o.Key, down);
        }
        if (down) run.Down.Add(index);
        else run.Down.Remove(index);
    }

    /// <summary>Advance the playing macro and build its report on top of the live input. Input thread.</summary>
    PadState StepMacro(MapConfig c, PadState live)
    {
        var run = _macro!;
        var now = run.Clock.Elapsed.TotalMilliseconds;
        var finished = run.Custom ? StepCustom(run, now) : StepRecorded(run, c, now);
        if (!finished)
        {
            var m = run.Axes;
            live.LeftX = Drive(m.LeftX, live.LeftX);
            live.RightY = Drive(m.RightY, live.RightY);
            live.LeftTrigger = Drive(m.LeftTrigger, live.LeftTrigger);
            live.RightTrigger = Drive(m.RightTrigger, live.RightTrigger);
            live.Buttons |= run.Bits;
            return live;
        }

        foreach (var i in run.Down.ToList()) SetMacroButton(run, i, false);
        _macro = null;
        Ui(() => Notify(nameof(MacroPlaying)));
        Status($"Macro '{run.Name}' completed", Tone.Success);
        return live;
    }

    // The macro drives an axis only while it is more than 3% away from rest; otherwise live input passes through
    static short Drive(short macro, short live) => Math.Abs((int)macro) > 983 ? macro : live;
    static byte Drive(byte macro, byte live) => macro > 7 ? macro : live;

    static int[] ActionButtons(JObj a) => (a.Arr("buttons") ?? new List<object?>()).Select(b => Json.ToInt(b)).ToArray();

    /// <summary>One report per press or release, so a quick release and press both reach the game.</summary>
    bool StepCustom(MacroRun run, double now)
    {
        while (run.Index < run.Items.Count)
        {
            if (run.Items[run.Index] is not JObj a)
            {
                run.Index++;
                continue;
            }
            var type = a.Str("type");
            var duration = DurationMs(a.Has("duration_ms") ? a["duration_ms"] : a["duration"]);
            switch (type)
            {
                case "press":
                case "release":
                    foreach (var b in ActionButtons(a)) SetMacroButton(run, b, type == "press");
                    run.Index++;
                    return false;
                case "wait":
                    if (!run.InStep)
                    {
                        run.InStep = true;
                        run.StepEnd = now + duration;
                    }
                    if (now < run.StepEnd) return false;
                    run.InStep = false;
                    run.Index++;
                    continue;
                case "hold":
                case "tap":
                    if (!run.InStep)
                    {
                        foreach (var b in ActionButtons(a)) SetMacroButton(run, b, true);
                        run.InStep = true;
                        run.StepEnd = now + duration;
                        return false;
                    }
                    if (now < run.StepEnd) return false;
                    foreach (var b in ActionButtons(a)) SetMacroButton(run, b, false);
                    run.InStep = false;
                    run.Index++;
                    return false;
                default:
                    run.Index++;
                    continue;
            }
        }
        return true;
    }

    bool StepRecorded(MacroRun run, MapConfig c, double now)
    {
        var seconds = now / 1000.0;
        JObj? frame = null;
        while (run.Index < run.Items.Count && run.Items[run.Index] is JObj f && f.Num("time") <= seconds)
        {
            frame = f;
            run.Index++;
        }
        while (run.Index < run.Items.Count && run.Items[run.Index] is not JObj) run.Index++;
        if (frame != null)
        {
            var axes = (frame.Arr("axes") ?? new List<object?>()).Select(v => Json.ToDouble(v)).ToArray();
            var pressed = (frame.Arr("buttons") ?? new List<object?>()).Select(v => Json.ToBool(v)).ToArray();
            var pedals = frame.Arr("pedal_axes")?.Select(v => Json.ToDouble(v)).ToArray();
            var map = c.Axes;
            var s = new PadState();
            if (map[0] < axes.Length)
            {
                // Neutral and steering limit follow the live buttons, as in 4.x
                var steer = Mapper.Steer(axes[map[0]] * 2 - 1, _buttons, c, _toggle, output: true);
                s.LeftX = (short)(int)(steer * 32767);
            }
            s.RightTrigger = (byte)(int)(255 * Pedals.Value("gas", axes, pedals, c.Pedals, map, c.InvertGas));
            s.LeftTrigger = (byte)(int)(255 * Pedals.Value("brake", axes, pedals, c.Pedals, map, c.InvertBrake));
            s.RightY = (short)(int)(32767 * Pedals.Value("clutch", axes, pedals, c.Pedals, map));
            run.Axes = s;
            foreach (var kv in run.Mapping)
                if (int.TryParse(kv.Key, out var i) && i < pressed.Length) SetMacroButton(run, i, pressed[i]);
        }
        return run.Index >= run.Items.Count && frame == null;
    }
}
