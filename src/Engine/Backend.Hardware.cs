using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>One request to apply steering range and center spring to the wheel.</summary>
sealed class HardwareRequest
{
    public int Id;
    public string Vendor = "";
    public string Hint = "";
    public int Degrees;
    public double Spring;
    public double?[] Effects = new double?[Wheel.MozaEffectCount];
    public bool Pulse;
    public bool ShowStatus;
    // results
    public bool RangeOk;
    public bool SpringOk;
    public int? Applied;
    public double?[]? EffectsHeld;
}

/// <summary>Runs slow driver calls off the UI thread, keeping at most one newer request queued, as 4.x did.</summary>
sealed class HardwareWorker
{
    const double PulseStrength = 0.01;
    readonly Action<HardwareRequest> _finished;
    readonly object _gate = new();
    HardwareRequest? _pending;
    bool _running;

    public HardwareWorker(Action<HardwareRequest> finished) { _finished = finished; }

    public void Submit(HardwareRequest r)
    {
        lock (_gate)
        {
            _pending = r;
            if (_running) return;
            _running = true;
        }
        ThreadPool.QueueUserWorkItem(_ => Run());
    }

    void Run()
    {
        while (true)
        {
            HardwareRequest? r;
            lock (_gate)
            {
                r = _pending;
                _pending = null;
                if (r == null)
                {
                    _running = false;
                    return;
                }
            }
            try { Apply(r); }
            catch (Exception e) { Log.Write("[WHEEL] " + e.Message); }
            _finished(r);
        }
    }

    static void Apply(HardwareRequest r)
    {
        if (r.Vendor == "moza")
        {
            if (Wheel.MozaReady())
            {
                r.RangeOk = Wheel.SetMozaRange(Math.Min(2000, r.Degrees));
                r.Applied = Wheel.MozaApplied;
                r.SpringOk = Wheel.SetMozaSpring(r.Spring);
                r.EffectsHeld = Wheel.SetMozaEffects(r.Effects);
            }
        }
        else if (r.Vendor == "logitech")
        {
            var protocols = new HashSet<string>(Wheel.LogitechFor(r.Hint).Select(d => d.Protocol));
            if (protocols.Overlaps(new[] { "lg4ff", "dfp", "g923_ps_mode", "hidpp_g920" }))
            {
                r.RangeOk = Wheel.SetLogitechRange(Math.Min(1080, r.Degrees), r.Hint, protocols.Contains("g923_ps_mode"));
                r.Applied = Wheel.LogitechApplied;
            }
            if (protocols.Overlaps(new[] { "lg4ff", "dfp" }))
            {
                if (r.Pulse)
                {
                    // Nudge autocenter away and back so the firmware reloads the baseline
                    Wheel.SetLogitechAutocenter(r.Spring >= PulseStrength ? 0 : PulseStrength);
                    Thread.Sleep(80);
                }
                r.SpringOk = Wheel.SetLogitechAutocenter(r.Spring);
            }
        }
    }
}

public sealed partial class Backend
{
    readonly HardwareWorker _hardware;
    int _hardwareRequest;
    int? _lastHardwareRange;
    readonly List<JObj> _rangeLog = new();

    static readonly string[] WheelTokens =
    {
        "wheel", "g29", "g920", "g923", "g27", "g25", "driving force", "thrustmaster", "t300", "t150", "t248", "t818", "tmx", "t-gt",
        "moza", "fanatec", "csl", "clubsport", "pxn", "hori racing", "hori wheel", "racing wheel apex", "simucube",
        "simagic", "asetek", "vrs", "cammus", "momo",
    };

    static readonly string[] PadTokens =
    {
        "xbox", "controller", "gamepad", "dualshock", "dualsense", "8bitdo", "stadia", "wireless controller", "game sir", "gamesir", "horipad",
    };

    string DeviceCategory()
    {
        var name = CurrentDeviceName().ToLowerInvariant();
        if (name.Length == 0 || name.Contains("no devices found") || name.Contains("scanning devices")) return "no_device";
        if (WheelTokens.Any(name.Contains)) return "wheel";
        if (PadTokens.Any(name.Contains)) return "gamepad";
        return "unknown_device";
    }

    bool UsesLogitechHid()
    {
        var name = CurrentDeviceName().ToLowerInvariant();
        if (name.Length == 0) return Profiles.LogitechHidProfiles.Contains(_currentProfile);
        return new[] { "logitech", "g29", "g920", "g923", "g27", "g25", "driving force", "momo" }.Any(name.Contains)
            && DeviceCategory() == "wheel";
    }

    string HardwareVendor()
    {
        var device = CurrentDeviceName().ToLowerInvariant();
        var text = device.Length > 0 ? device : _currentProfile.ToLowerInvariant();
        if (DeviceCategory() == "gamepad") return "gamepad";
        if (UsesLogitechHid()) return "logitech";
        if (text.Contains("moza")) return "moza";
        if (text.Contains("fanatec")) return "fanatec";
        if (text.Contains("thrustmaster") || new[] { "t300", "t500", "t150", "t248", "t-gt", "t818", "tmx" }.Any(text.Contains)) return "thrustmaster";
        if (text.Contains("pxn")) return "pxn";
        if (text.Contains("hori")) return "hori";
        if (new[] { "simucube", "simagic", "asetek", "invicta", "vrs", "cammus", "directforce", "la prima", "forte" }.Any(text.Contains)) return "directdrive";
        return "unknown";
    }

    string LogitechHint() => $"{CurrentDeviceName()} {_currentProfile}";

    /// <summary>True when the selected device is a wheel brand TrueAxis can drive directly (Logitech or MOZA).</summary>
    public bool HardwareCapable => HardwareVendor() is "logitech" or "moza";

    public string CenterSpringHint => HardwareCapable
        ? $"Hardware autocenter at {(int)Math.Round(_centerSpring * 100)}%"
        : "Hardware autocenter needs a Logitech or MOZA wheel";

    void Reassert(bool pulse = false, bool showStatus = false)
    {
        if (ReadOnly) return;
        SyncTrackmaniaLights();
        var vendor = HardwareVendor();
        if (vendor is not ("logitech" or "moza"))
        {
            if (showStatus) Status("Hardware controls unavailable for this device. Pedal and button mapping still work.", Tone.Warning);
            return;
        }
        _hardware.Submit(new HardwareRequest
        {
            Id = ++_hardwareRequest,
            Vendor = vendor,
            Hint = LogitechHint(),
            Degrees = _steeringRange,
            Spring = Math.Max(0, Math.Min(1, _centerSpring)),
            Effects = (double?[])_mozaEffects.Clone(),
            Pulse = pulse,
            ShowStatus = showStatus,
        });
    }

    void ReassertHardware(bool showStatus) => Reassert(pulse: true, showStatus: showStatus);

    void HardwareFinished(HardwareRequest r)
    {
        // Sliders never moved show what the base already holds, so nothing set in Pit House gets overwritten
        if (r.EffectsHeld is { } held)
        {
            for (var i = 0; i < held.Length; i++)
                if (_mozaEffects[i] == null && held[i] != null)
                {
                    _mozaEffects[i] = held[i];
                    Notify(EffectNames[i]);
                }
            // Rows show only for settings this wheel answers
            var has = held.Select(v => v != null).ToArray();
            if (!has.SequenceEqual(_mozaHas))
            {
                _mozaHas = has;
                Notify(nameof(MozaHas));
            }
        }
        SyncTrackmaniaLights();
        // A result for an older device or setting must not overwrite the current one
        if (r.Id != _hardwareRequest || r.Hint != LogitechHint()) return;
        SetAppliedRange(r.RangeOk || r.Vendor == "moza" ? r.Applied : null);
        if (!r.ShowStatus) return;
        if (r.RangeOk || r.SpringOk) Status("Wheel hardware settings refreshed", Tone.Success);
        else Status("Hardware controls unavailable for this device. Pedal and button mapping still work.", Tone.Warning);
    }

    void SetAppliedRange(int? range)
    {
        if (_lastHardwareRange == range) return;
        _lastHardwareRange = range;
        Publish();
    }

    public void SetSteeringRange(int degrees)
    {
        var v = Math.Max(10, Math.Min(MaxSteeringRange, degrees));
        if (v == _steeringRange) return;
        _steeringRange = v;
        Notify(nameof(SteeringRange));
        Restart(_hardwareApplyTimer);
        SaveSettings();
    }

    static readonly string[] EffectNames =
    {
        nameof(MozaDamper), nameof(MozaFriction), nameof(MozaInertia), nameof(MozaSpeed), nameof(MozaStrength), nameof(MozaTorque),
        nameof(MozaHandsOff), nameof(MozaLightMode), nameof(MozaBrightness),
    };
    readonly double?[] _mozaEffects = new double?[Wheel.MozaEffectCount];
    bool[] _mozaHas = new bool[Wheel.MozaEffectCount];
    readonly TrackmaniaLights _trackmaniaLights = new();
    bool _gameLights;

    public bool GameLights
    {
        get => _gameLights;
        set
        {
            if (_gameLights == value) return;
            _gameLights = value;
            Notify(nameof(GameLights));
            SyncTrackmaniaLights();
            SaveSettings();
        }
    }

    void SyncTrackmaniaLights() =>
        _trackmaniaLights.Enabled = !ReadOnly && _gameLights && MozaLightMode == 0 && MozaHas(7);

    public bool IsMoza => HardwareVendor() == "moza";
    public bool MozaHas(int index) => IsMoza && _mozaHas[index];
    public double MozaDamper => _mozaEffects[0] ?? 0;
    public double MozaFriction => _mozaEffects[1] ?? 0;
    public double MozaInertia => _mozaEffects[2] ?? 0;
    public double MozaSpeed => _mozaEffects[3] ?? 0;
    public double MozaStrength => _mozaEffects[4] ?? 0;
    public double MozaTorque => _mozaEffects[5] ?? 0;
    public bool MozaHandsOff => _mozaEffects[6] >= 0.5;
    public double MozaLightMode => _mozaEffects[7] ?? 0;
    public double MozaBrightness => _mozaEffects[8] ?? 0;
    public void TestLights() => ThreadPool.QueueUserWorkItem(_ =>
    {
        if (!Wheel.TestMozaLights()) Status("Wheel lights did not answer", Tone.Warning);
    });

    public void SetMozaEffect(int index, double value)
    {
        var v = Math.Max(0, Math.Min(1, value));
        if (_mozaEffects[index] is { } old && Math.Abs(v - old) < 1e-9) return;
        _mozaEffects[index] = v;
        Notify(EffectNames[index]);
        if (index == 7) SyncTrackmaniaLights();
        Restart(_hardwareApplyTimer);
        SaveSettings();
    }

    public void SetCenterSpring(double value)
    {
        var v = Math.Max(0, Math.Min(1, value));
        if (Math.Abs(v - _centerSpring) < 1e-9) return;
        _centerSpring = v;
        Notify(nameof(CenterSpring), nameof(CenterSpringHint));
        Restart(_hardwareApplyTimer);
        SaveSettings();
    }

    // ---- hardware test dialog ----

    bool RangeSupported(List<HidInfo> logitech)
    {
        var vendor = HardwareVendor();
        if (vendor == "moza") return Wheel.MozaReady();
        if (vendor != "logitech") return false;
        return logitech.Any(d => d.Protocol is "lg4ff" or "dfp" or "g923_ps_mode" or "hidpp_g920");
    }

    string UnsupportedMessage(string control, List<string> protocols)
    {
        var vendor = HardwareVendor();
        var category = DeviceCategory();
        if (category == "no_device") return "No input device selected";
        if (category == "gamepad") return "Selected device is a controller; hardware steering range only applies to force-feedback wheels";
        return vendor switch
        {
            "logitech" => $"Logitech hardware {control} needs a supported HID range provider (detected: {(protocols.Count > 0 ? string.Join(", ", protocols) : "none")})",
            "moza" => $"MOZA {control} needs the MOZA SDK bridge ({Wheel.MozaSdkStatus()})",
            "fanatec" => $"Fanatec {control} needs official Fanatec SDK support",
            "thrustmaster" => $"Thrustmaster {control} needs the Thrustmaster Control Panel, My Thrustmaster, or private SDK access",
            "pxn" => $"PXN {control} needs the PXN Wheel app or a verified vendor protocol",
            "hori" => $"HORI {control} needs the HORI Device Manager app or a verified vendor protocol",
            "directdrive" => $"{control} needs this wheelbase vendor's app or SDK",
            _ => $"Hardware {control} not supported for this wheel yet",
        };
    }

    /// <summary>The hardware report shown in the test dialog and sent with a range report. Enumerates HID, so call it off the UI thread.</summary>
    JObj HardwareSnapshot(string device, string profile, string hint)
    {
        var vendor = HardwareVendor();
        var logitech = vendor == "logitech" ? Wheel.LogitechFor(hint) : new List<HidInfo>();
        var protocols = logitech.Select(d => d.Protocol).Where(p => p.Length > 0).Distinct().OrderBy(p => p).ToList();
        var rangeProtocols = vendor switch
        {
            "logitech" => protocols,
            "moza" => new List<string> { Wheel.MozaReady() ? "moza_sdk" : "moza_diagnostic" },
            "thrustmaster" or "fanatec" or "pxn" or "hori" or "directdrive" => new List<string> { vendor + "_diagnostic" },
            _ => new List<string>(),
        };
        var supported = RangeSupported(logitech);
        var category = DeviceCategory();
        var diagnostic = Wheel.Candidates(hint);
        var provider = vendor switch
        {
            "logitech" => "logitech_hid",
            "moza" => "moza_sdk",
            "gamepad" or "unknown" => "diagnostic_only",
            _ => vendor + "_diagnostic",
        };
        string reason;
        if (category == "no_device") reason = "no_device";
        else if (category == "gamepad") reason = "gamepad_only";
        else if (vendor == "logitech") reason = supported ? "logitech_hardware_supported" : "logitech_no_supported_endpoint";
        else if (vendor == "moza") reason = Wheel.MozaReady() ? "moza_sdk_ready" : "moza_sdk_missing";
        else if (vendor is "fanatec" or "thrustmaster" or "directdrive" or "pxn" or "hori") reason = vendor + "_sdk_required";
        else if (category == "wheel") reason = "wheel_detected_no_protocol";
        else reason = protocols.Count > 0 ? "protocol_detected_wrong_selection" : "unknown_device";

        var providerDevices = vendor == "logitech" ? logitech : vendor == "moza" ? diagnostic.Where(d => Wheel.VendorLabel(d) == "moza").ToList() : new List<HidInfo>();
        List<JObj> log;
        lock (_rangeLog) log = _rangeLog.Skip(Math.Max(0, _rangeLog.Count - 8)).ToList();
        return new JObj
        {
            ["selectedDevice"] = device.Length > 0 ? device : "No device selected",
            ["profile"] = profile,
            ["hint"] = hint,
            ["supported"] = supported,
            ["provider"] = provider,
            ["supportReason"] = reason,
            ["deviceCategory"] = category,
            ["profileSource"] = _profileSource,
            ["protocols"] = rangeProtocols.Cast<object?>().ToList(),
            ["candidates"] = providerDevices.Select(d => (object?)Wheel.Summary(d)).ToList(),
            ["diagnosticHidCandidates"] = diagnostic.Select(d => (object?)Wheel.Summary(d)).ToList(),
            ["message"] = supported ? "Ready to test real hardware range" : UnsupportedMessage("steering range", protocols),
            ["lastApplied"] = _lastHardwareRange is { } r ? (long)r : "",
            ["joysticks"] = InputHub.Instance.Inventory().Cast<object?>().ToList(),
            ["testLog"] = log.Cast<object?>().ToList(),
        };
    }

    public Task<JObj> HardwareSnapshotAsync()
    {
        string device = CurrentDeviceName(), profile = _currentProfile, hint = LogitechHint();
        return Task.Run(() => HardwareSnapshot(device, profile, hint));
    }

    void AddLog(JObj entry)
    {
        lock (_rangeLog)
        {
            _rangeLog.Add(entry);
            if (_rangeLog.Count > 20) _rangeLog.RemoveRange(0, _rangeLog.Count - 20);
        }
    }

    static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>Send a range command now and log the result. Returns the status line.</summary>
    public Task<JObj> RunRangeTestAsync(int degrees, bool modeSwitch = false)
    {
        degrees = Math.Max(10, Math.Min(MaxSteeringRange, degrees));
        string device = CurrentDeviceName(), profile = _currentProfile, hint = LogitechHint(), vendor = HardwareVendor();
        if (modeSwitch) degrees = Math.Max(180, Math.Min(900, _steeringRange));
        var target = degrees;
        var request = ++_hardwareRequest;
        return Task.Run(() =>
        {
            bool ok;
            int? applied = null;
            string status;
            var logitech = vendor == "logitech" ? Wheel.LogitechFor(hint) : new List<HidInfo>();
            if (modeSwitch)
            {
                ok = Wheel.SetLogitechRange(target, hint, allowModeSwitch: true);
                applied = ok ? Wheel.LogitechApplied : null;
                status = Wheel.LogitechStatus.Length > 0 ? Wheel.LogitechStatus : ok ? "G923 mode switch command sent" : "G923 mode switch failed";
            }
            else if (!RangeSupported(logitech))
            {
                ok = false;
                status = UnsupportedMessage("steering range", logitech.Select(d => d.Protocol).Distinct().ToList());
            }
            else if (vendor == "moza")
            {
                ok = Wheel.SetMozaRange(target);
                applied = Wheel.MozaApplied;
                status = ok ? $"Range command sent: {applied} deg" : Wheel.MozaStatus.Length > 0 ? Wheel.MozaStatus : "MOZA hardware steering range command failed";
            }
            else
            {
                ok = Wheel.SetLogitechRange(target, hint, logitech.Any(d => d.Protocol == "g923_ps_mode"));
                applied = ok ? Wheel.LogitechApplied : null;
                status = ok ? $"Range command sent: {applied} deg" : Wheel.LogitechStatus.Length > 0 ? Wheel.LogitechStatus : "Hardware steering range command failed";
            }
            Ui(() =>
            {
                if (request == _hardwareRequest && hint == LogitechHint()) SetAppliedRange(applied);
            });
            var entry = new JObj
            {
                ["time"] = Now(),
                ["type"] = modeSwitch ? "g923_mode_switch" : "range",
                ["requested"] = (long)target,
                ["applied"] = applied is { } a ? (long)a : "",
                ["ok"] = ok,
                ["status"] = status,
                ["device"] = device,
                ["profile"] = profile,
                ["protocols"] = logitech.Select(d => (object?)d.Protocol).Distinct().ToList(),
            };
            AddLog(entry);
            Status(status, ok ? Tone.Success : Tone.Warning);
            return entry;
        });
    }

    public void RecordRangeConfirmation(int degrees, string confirmation)
    {
        var c = (confirmation ?? "skip").ToLowerInvariant();
        if (c is not ("yes" or "no" or "skip")) c = "skip";
        JObj? command;
        lock (_rangeLog)
            command = _rangeLog.LastOrDefault(e => e.Str("type") is "range" or "g923_mode_switch" && e.Int("requested") == degrees);
        var applied = command?["applied"];
        var entry = new JObj
        {
            ["time"] = Now(),
            ["type"] = "physical_confirmation",
            ["requested"] = (long)degrees,
            ["applied"] = applied is long ? applied : _lastHardwareRange is { } r ? (long)r : "",
            ["commandStatus"] = command?.Str("status") ?? "",
            ["ok"] = c == "yes",
            ["status"] = "Physical lock confirmation: " + c,
            ["device"] = CurrentDeviceName(),
            ["profile"] = _currentProfile,
        };
        AddLog(entry);
        SendHardwareReport(auto: true);
    }

    public async Task<string> HardwareReportTextAsync()
    {
        var report = await HardwareSnapshotAsync();
        report["copiedAt"] = Now();
        report["appVersion"] = CurrentVersion;
        return Json.Write(report);
    }
}
