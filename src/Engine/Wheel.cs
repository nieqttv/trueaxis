using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>
/// Physical wheel controls: steering range and autocenter for Logitech (lg4ff, DFP, G923 PS mode, HID++ on G920/G923 Xbox)
/// and steering range for MOZA over its serial port or the official SDK. The protocol bytes are the ones 4.x sent.
/// </summary>
public static class Wheel
{
    public const int LogitechVid = 0x046d;
    public const int MozaVid = 0x346e;

    static readonly Dictionary<int, string> LogitechPids = new()
    {
        [0xc202] = "WingMan Formula (Yellow)", [0xc20e] = "WingMan Formula GP", [0xc293] = "WingMan Formula Force GP",
        [0xc294] = "Driving Force / Formula EX", [0xc295] = "Momo Force", [0xc298] = "Driving Force Pro", [0xc299] = "G25",
        [0xc29a] = "Driving Force GT", [0xc29b] = "G27", [0xc29c] = "Speed Force Wireless", [0xca03] = "MOMO Racing USB",
        [0xca04] = "Racing Wheel USB", [0xc24f] = "G29", [0xc260] = "G29 (PS4 native)", [0xc262] = "G920",
        [0xc266] = "G923 (PS4/PC)", [0xc267] = "G923 (PS4/PC pre-switch)", [0xc26d] = "G923 (Xbox/PC)", [0xc26e] = "G923 (Xbox/PC alt)",
        [0xc268] = "Logitech Pro Racing Wheel (PlayStation/PC)", [0xc272] = "Logitech Pro Racing Wheel (Xbox/PC)",
    };

    static readonly HashSet<int> Lg4ffPids = new() { 0xc299, 0xc29a, 0xc29b, 0xc24f, 0xc260, 0xc266 };
    static readonly HashSet<int> DfpPids = new() { 0xc298 };
    static readonly HashSet<int> G923PsPids = new() { 0xc267 };
    static readonly HashSet<int> HidppPids = new() { 0xc262, 0xc26d, 0xc26e };
    static readonly HashSet<int> ClassicAutocenterPids = new(Lg4ffPids.Concat(DfpPids));

    const int HidppFfbPage = 0x8123;
    const byte HidppGetAperture = 0x51, HidppSetAperture = 0x61, HidppSwId = 0x01;

    static readonly Dictionary<int, string> KnownVendors = new()
    {
        [0x046d] = "logitech", [0x044f] = "thrustmaster", [0x0eb7] = "fanatec", [MozaVid] = "moza",
    };

    static readonly Dictionary<int, string> ProductVendors = new()
    {
        [0x11ff] = "pxn", [0x36e6] = "pxn", [0x0483] = "directdrive", [0x3670] = "directdrive", [0x16d0] = "directdrive",
        [0x2433] = "directdrive", [0x1209] = "directdrive", [0x1fc9] = "directdrive", [0x3416] = "directdrive",
    };

    static readonly Dictionary<(int, int), string> KnownProducts = new()
    {
        [(0x046d, 0xc202)] = "Logitech WingMan Formula Yellow", [(0x046d, 0xc20e)] = "Logitech WingMan Formula GP",
        [(0x046d, 0xc293)] = "Logitech WingMan Formula Force GP", [(0x046d, 0xc294)] = "Logitech Driving Force / Formula EX",
        [(0x046d, 0xc295)] = "Logitech Momo Force", [(0x046d, 0xc298)] = "Logitech Driving Force Pro", [(0x046d, 0xc299)] = "Logitech G25",
        [(0x046d, 0xc29a)] = "Logitech Driving Force GT", [(0x046d, 0xc29b)] = "Logitech G27", [(0x046d, 0xc29c)] = "Logitech Speed Force Wireless",
        [(0x046d, 0xca03)] = "Logitech MOMO Racing USB", [(0x046d, 0xca04)] = "Logitech Racing Wheel USB", [(0x046d, 0xc24f)] = "Logitech G29",
        [(0x046d, 0xc260)] = "Logitech G29 PS4/initial", [(0x046d, 0xc261)] = "Logitech G920 initial/Xbox", [(0x046d, 0xc262)] = "Logitech G920",
        [(0x046d, 0xc266)] = "Logitech G923 PS4/PC", [(0x046d, 0xc267)] = "Logitech G923 PS pre-switch", [(0x046d, 0xc26d)] = "Logitech G923 Xbox initial",
        [(0x046d, 0xc26e)] = "Logitech G923 Xbox/PC", [(0x046d, 0xc268)] = "Logitech Pro Racing Wheel PlayStation/PC",
        [(0x046d, 0xc269)] = "Logitech Pro Racing Wheel PS mode", [(0x046d, 0xc272)] = "Logitech Pro Racing Wheel Xbox/PC",
        [(0x044f, 0xb65e)] = "Thrustmaster T500RS", [(0x044f, 0xb666)] = "Thrustmaster TX bootloader / initial",
        [(0x044f, 0xb66d)] = "Thrustmaster T300RS GT", [(0x044f, 0xb66e)] = "Thrustmaster T300RS", [(0x044f, 0xb66f)] = "Thrustmaster Ferrari F1 Advanced T300",
        [(0x044f, 0xb669)] = "Thrustmaster TX 458 Italia", [(0x044f, 0xb677)] = "Thrustmaster T150", [(0x044f, 0xb67f)] = "Thrustmaster TMX",
        [(0x044f, 0xb684)] = "Thrustmaster T-GT", [(0x044f, 0xb689)] = "Thrustmaster TS-PC", [(0x044f, 0xb692)] = "Thrustmaster TS-XW",
        [(0x044f, 0xb696)] = "Thrustmaster T248",
        [(0x0eb7, 0x0001)] = "Fanatec ClubSport Wheel Base V2", [(0x0eb7, 0x0004)] = "Fanatec ClubSport Wheel Base V2.5",
        [(0x0eb7, 0x0005)] = "Fanatec CSL Elite Wheel Base PS4", [(0x0eb7, 0x0006)] = "Fanatec Podium Wheel Base DD1",
        [(0x0eb7, 0x0007)] = "Fanatec Podium Wheel Base DD2", [(0x0eb7, 0x0011)] = "Fanatec CSR Elite / Forza Motorsport Wheel Base",
        [(0x0eb7, 0x0020)] = "Fanatec CSL DD / DD Pro / ClubSport DD", [(0x0eb7, 0x0197)] = "Fanatec Porsche 911 Turbo S / GT3 RS V2",
        [(0x0eb7, 0x0e03)] = "Fanatec CSL Elite Wheel Base",
        [(MozaVid, 0x0000)] = "MOZA R16 / R21", [(MozaVid, 0x0002)] = "MOZA R9", [(MozaVid, 0x0004)] = "MOZA R5",
        [(MozaVid, 0x0005)] = "MOZA R3", [(MozaVid, 0x0006)] = "MOZA R12",
        [(0x11ff, 0x3245)] = "PXN V10", [(0x11ff, 0x1212)] = "PXN V12", [(0x11ff, 0x1112)] = "PXN V12 Lite", [(0x11ff, 0x1211)] = "PXN V12 Lite SE",
        [(0x36e6, 0x400f)] = "PXN VD6", [(0x0f0d, 0x00a4)] = "HORI Racing Wheel Apex", [(0x0f0d, 0x0156)] = "HORI Racing Wheel Apex",
        [(0x0f0d, 0x017a)] = "HORI Truck Control System", [(0x0483, 0x0522)] = "Simagic M10 / Alpha", [(0x3670, 0x0500)] = "Simagic EVO Sport",
        [(0x3670, 0x0501)] = "Simagic EVO", [(0x3670, 0x0502)] = "Simagic EVO Pro", [(0x16d0, 0x0d5a)] = "Simucube 1",
        [(0x16d0, 0x0d61)] = "Simucube 2 Sport", [(0x16d0, 0x0d60)] = "Simucube 2 Pro", [(0x16d0, 0x0d5f)] = "Simucube 2 Ultimate",
        [(0x2433, 0xf300)] = "Asetek Invicta", [(0x2433, 0xf301)] = "Asetek Forte", [(0x2433, 0xf303)] = "Asetek La Prima",
        [(0x2433, 0xf306)] = "Asetek Tony Kanaan", [(0x0483, 0xa355)] = "VRS DirectForce Pro", [(0x1209, 0xffb0)] = "OpenFFBoard",
        [(0x1fc9, 0x804c)] = "SimXperience AccuForce Pro", [(0x3416, 0x0301)] = "Cammus C5", [(0x3416, 0x0302)] = "Cammus C12",
    };

    static readonly HashSet<string> HintStopTokens = new()
    {
        "usb", "hid", "device", "controller", "gamepad", "wireless", "advanced", "optical", "mouse", "keyboard", "audio", "interface",
    };

    // Last result of a range command, shown in the hardware test and status line
    public static volatile string LogitechStatus = "";
    public static int? LogitechApplied;
    public static volatile string MozaStatus = "";
    public static int? MozaApplied;

    // ---- discovery ----

    static string Text(HidInfo d) => $"{d.Name} {d.Manufacturer} {d.Product} {d.Serial}".ToLowerInvariant();

    public static string VendorLabel(HidInfo d)
    {
        if (KnownVendors.TryGetValue(d.VendorId, out var v)) return v;
        if (ProductVendors.TryGetValue(d.VendorId, out v)) return v;
        var t = Text(d);
        if (t.Contains("thrustmaster") || t.Contains("guillemot")) return "thrustmaster";
        if (t.Contains("fanatec") || t.Contains("endor")) return "fanatec";
        if (t.Contains("moza")) return "moza";
        if (t.Contains("pxn")) return "pxn";
        if (t.Contains("hori")) return "hori";
        if (new[] { "simucube", "simagic", "asetek", "vrs", "cammus" }.Any(t.Contains)) return "directdrive";
        return "";
    }

    static string SupportKind(string vendor, int pid)
    {
        if (vendor == "logitech")
            return Lg4ffPids.Contains(pid) || DfpPids.Contains(pid) || G923PsPids.Contains(pid) || HidppPids.Contains(pid)
                ? "real_command_public" : "diagnostic_only";
        if (vendor == "moza") return "sdk_available";
        if (vendor is "thrustmaster" or "fanatec" or "pxn" or "hori" or "directdrive") return "vendor_app_only";
        return "diagnostic_only";
    }

    static string LogitechProtocol(int pid) =>
        Lg4ffPids.Contains(pid) ? "lg4ff" :
        DfpPids.Contains(pid) ? "dfp" :
        G923PsPids.Contains(pid) ? "g923_ps_mode" :
        HidppPids.Contains(pid) ? "hidpp_g920" : "unsupported";

    static string DiagnosticProtocol(HidInfo d)
    {
        var vendor = VendorLabel(d);
        if (vendor == "logitech") return LogitechProtocol(d.ProductId);
        if (vendor is "thrustmaster" or "fanatec" or "moza" or "pxn" or "hori" or "directdrive") return vendor + "_diagnostic";
        return "wheel_diagnostic";
    }

    static int EndpointPriority(HidInfo d)
    {
        switch (d.Protocol)
        {
            case "lg4ff":
            case "dfp":
                if (d.UsagePage >= 0xff00) return 0;
                return d.Interface is not (-1 or 0) ? 1 : 2;
            case "g923_ps_mode": return 3;
            case "hidpp_g920": return 4;
            default: return 9;
        }
    }

    static (bool, string) IsWheelCandidate(HidInfo d, string hint)
    {
        var t = Text(d);
        if (KnownProducts.ContainsKey((d.VendorId, d.ProductId))) return (true, "known_vid_pid");
        if (KnownVendors.TryGetValue(d.VendorId, out var v)) return (true, v);
        if (ProductVendors.TryGetValue(d.VendorId, out v)) return (true, v);
        if (Profiles.WheelNameTokens.Any(t.Contains)) return (true, "name_match");
        if (Profiles.GamepadNameTokens.Any(t.Contains)) return (false, "gamepad");
        var h = (hint ?? "").ToLowerInvariant();
        if (h.Length > 0 && Profiles.WheelNameTokens.Any(h.Contains))
        {
            var tokens = Regex.Split(h, "[^a-z0-9]+").Where(x => x.Length >= 3 && !HintStopTokens.Contains(x));
            if (tokens.Any(t.Contains)) return (true, "selected_device_match");
        }
        return (false, "");
    }

    /// <summary>Wheel-like HID endpoints across vendors, for diagnostics and reports.</summary>
    public static List<HidInfo> Candidates(string hint)
    {
        List<HidInfo> all;
        try { all = Hid.Enumerate(); }
        catch { return new List<HidInfo>(); }
        var list = new List<HidInfo>();
        foreach (var d in all)
        {
            var (ok, reason) = IsWheelCandidate(d, hint);
            if (!ok) continue;
            d.Name = KnownProducts.TryGetValue((d.VendorId, d.ProductId), out var kn) ? kn
                : LogitechPids.TryGetValue(d.ProductId, out var ln) ? ln
                : d.Product.Length > 0 ? d.Product
                : VendorLabel(d) is { Length: > 0 } vl ? vl : "Unknown HID device";
            d.Protocol = DiagnosticProtocol(d);
            d.SupportKind = SupportKind(VendorLabel(d), d.ProductId);
            d.MatchReason = reason;
            list.Add(d);
        }
        return list
            .OrderBy(EndpointPriority)
            .ThenBy(d => KnownVendors.ContainsKey(d.VendorId) ? 0 : 1)
            .ThenBy(d => d.Manufacturer, StringComparer.Ordinal)
            .ThenBy(d => d.Product, StringComparer.Ordinal)
            .ThenBy(d => d.Interface < 0 ? 99 : d.Interface)
            .ThenBy(d => d.UsagePage)
            .ThenBy(d => d.Usage)
            .Take(32)
            .ToList();
    }

    static List<HidInfo> LogitechDevices()
    {
        List<HidInfo> all;
        try { all = Hid.Enumerate(LogitechVid); }
        catch { return new List<HidInfo>(); }
        var rank = new Dictionary<string, int> { ["lg4ff"] = 0, ["dfp"] = 1, ["g923_ps_mode"] = 2, ["hidpp_g920"] = 3 };
        var list = all.Where(d => LogitechPids.ContainsKey(d.ProductId)).ToList();
        foreach (var d in list)
        {
            d.Name = LogitechPids.TryGetValue(d.ProductId, out var n) ? n : d.Product.Length > 0 ? d.Product : "Unknown";
            d.Protocol = LogitechProtocol(d.ProductId);
        }
        return list
            .OrderBy(d => rank.TryGetValue(d.Protocol, out var r) ? r : 9)
            .ThenBy(EndpointPriority)
            .ThenBy(d => d.Interface < 0 ? 99 : d.Interface)
            .ThenBy(d => d.UsagePage)
            .ThenBy(d => d.Usage)
            .ToList();
    }

    static bool PidMatchesHint(int pid, string hint)
    {
        var h = (hint ?? "").ToLowerInvariant();
        if (h.Length == 0) return true;
        if (pid is 0xc24f or 0xc260) return h.Contains("g29");
        if (pid == 0xc262) return h.Contains("g920");
        if (pid is 0xc266 or 0xc267 or 0xc26d or 0xc26e) return h.Contains("g923");
        if (pid == 0xc29b) return h.Contains("g27");
        if (pid == 0xc299) return h.Contains("g25");
        if (pid == 0xc29c) return h.Contains("driving force gt") || h.Contains("dfgt");
        if (pid == 0xc298) return h.Contains("driving force pro");
        return true;
    }

    static bool HintHasModel(string hint)
    {
        var h = (hint ?? "").ToLowerInvariant();
        return new[] { "g29", "g920", "g923", "g27", "g25", "driving force gt", "driving force pro", "dfgt" }.Any(h.Contains);
    }

    /// <summary>Logitech endpoints for the selected wheel; with no model in the hint, every Logitech wheel.</summary>
    public static List<HidInfo> LogitechFor(string hint)
    {
        var devices = LogitechDevices();
        var matched = devices.Where(d => PidMatchesHint(d.ProductId, hint)).ToList();
        if (!string.IsNullOrEmpty(hint) && HintHasModel(hint)) return matched;
        return matched.Count > 0 ? matched : devices;
    }

    public static List<string> LogitechProtocols(string hint)
    {
        try { return LogitechFor(hint).Select(d => d.Protocol).Where(p => p.Length > 0).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList(); }
        catch { return new List<string>(); }
    }

    // ---- commands ----

    static bool WriteReport(string path, byte[] report)
    {
        try
        {
            using var h = HidDevice.Open(path);
            return h.Write(report) >= report.Length;
        }
        catch
        {
            return false;
        }
    }

    static List<byte[]> RangeReports(int pid, int degrees)
    {
        if (Lg4ffPids.Contains(pid))
            return new List<byte[]> { new byte[] { 0x00, 0xf8, 0x81, (byte)(degrees & 0xff), (byte)((degrees >> 8) & 0xff), 0, 0, 0 } };
        if (DfpPids.Contains(pid))
        {
            var full = degrees > 200 ? 900 : 200;
            var reports = new List<byte[]> { new byte[] { 0x00, 0xf8, (byte)(degrees > 200 ? 0x03 : 0x02), 0, 0, 0, 0, 0 } };
            var fine = new byte[] { 0x00, 0x81, 0x0b, 0, 0, 0, 0, 0 };
            if (degrees != 200 && degrees != 900)
            {
                var startLeft = ((full - degrees + 1) * 2047) / full;
                var startRight = 0xfff - startLeft;
                fine[3] = (byte)(startLeft >> 4);
                fine[4] = (byte)(startRight >> 4);
                fine[5] = 0xff;
                fine[6] = (byte)(((startRight & 0xe) << 4) | (startLeft & 0xe));
                fine[7] = 0xff;
            }
            reports.Add(fine);
            return reports;
        }
        return new List<byte[]>();
    }

    static bool SetClassicRange(int degrees, string hint)
    {
        foreach (var d in LogitechFor(hint))
        {
            if (d.Protocol is not ("lg4ff" or "dfp")) continue;
            var applied = d.Protocol == "dfp" ? Math.Max(40, Math.Min(900, degrees)) : degrees;
            var reports = RangeReports(d.ProductId, applied);
            if (reports.Count == 0) continue;
            if (reports.All(r => WriteReport(d.Path, r)))
            {
                LogitechApplied = applied;
                Log.Write($"[WHEEL HID] {d.Name} range report accepted via {d.Protocol} on interface {d.Interface}");
                return true;
            }
        }
        return false;
    }

    static bool SwitchG923ToNative(string hint)
    {
        var switched = false;
        foreach (var d in LogitechFor(hint))
        {
            if (d.Protocol != "g923_ps_mode") continue;
            switched |= WriteReport(d.Path, new byte[] { 0x30, 0xf8, 0x09, 0x07, 0x01, 0x01, 0x00, 0x00 });
        }
        if (switched) Thread.Sleep(1000);
        return switched;
    }

    static byte[] HidppReport(byte feature, byte command, params byte[] args)
    {
        var r = new byte[20];
        r[0] = 0x11;
        r[1] = 0xff;
        r[2] = feature;
        r[3] = (byte)(command | HidppSwId);
        Array.Copy(args, 0, r, 4, Math.Min(16, args.Length));
        return r;
    }

    /// <summary>Send a HID++ long report and wait for its answer. Null on error or timeout; the parameter bytes otherwise.</summary>
    static byte[]? HidppExchange(HidDevice h, byte feature, byte command, params byte[] args)
    {
        var report = HidppReport(feature, command, args);
        if (h.Write(report) < report.Length) return null;
        var sent = (byte)(command | HidppSwId);
        var deadline = DateTime.UtcNow.AddMilliseconds(350);
        while (DateTime.UtcNow < deadline)
        {
            var r = h.Read(120);
            if (r.Length < 4 || (r[0] != 0x10 && r[0] != 0x11 && r[0] != 0x12)) continue;
            if (r[2] == 0xff && r.Length >= 6 && r[3] == feature && r[4] == sent) return null;
            if (r[2] == feature && r[3] == sent) return r.Skip(4).ToArray();
        }
        return null;
    }

    static bool SetHidppRange(int degrees, string hint)
    {
        degrees = Math.Max(180, Math.Min(900, degrees));
        foreach (var d in LogitechFor(hint))
        {
            if (d.Protocol != "hidpp_g920") continue;
            // Feature reports cannot carry the answer, so only the write path can confirm the aperture
            try
            {
                using var h = HidDevice.Open(d.Path);
                var root = HidppExchange(h, 0x00, 0x00, HidppFfbPage >> 8, HidppFfbPage & 0xff);
                if (root == null || root.Length == 0 || root[0] == 0) continue;
                var feature = root[0];
                HidppExchange(h, feature, HidppSetAperture, (byte)((degrees >> 8) & 0xff), (byte)(degrees & 0xff));
                Thread.Sleep(50);
                var get = HidppExchange(h, feature, HidppGetAperture);
                if (get != null && get.Length >= 2 && ((get[0] << 8) | get[1]) == degrees)
                {
                    Log.Write($"[WHEEL HID] {d.Name} HID++ aperture confirmed at {degrees} deg");
                    return true;
                }
            }
            catch { }
            try
            {
                using var h = HidDevice.Open(d.Path);
                h.SendFeature(HidppReport(0x00, 0x00, HidppFfbPage >> 8, HidppFfbPage & 0xff));
            }
            catch { }
        }
        return false;
    }

    public static bool SetLogitechRange(int degrees, string hint, bool allowModeSwitch)
    {
        LogitechApplied = null;
        degrees = Math.Max(10, Math.Min(1080, degrees));
        if (SetClassicRange(degrees, hint))
        {
            LogitechStatus = $"Classic Logitech hardware range command accepted: {LogitechApplied} degrees";
            return true;
        }
        var psMode = LogitechFor(hint).Any(d => d.Protocol == "g923_ps_mode");
        if (allowModeSwitch && psMode)
        {
            if (SwitchG923ToNative(hint) && SetClassicRange(degrees, hint))
            {
                LogitechStatus = $"G923 PS-mode switched and range command accepted: {LogitechApplied} degrees";
                return true;
            }
        }
        else if (psMode)
        {
            LogitechStatus = "G923 is in PS pre-switch mode; run the hardware diagnostic mode-switch test";
        }
        if (SetHidppRange(degrees, hint))
        {
            LogitechApplied = Math.Max(180, Math.Min(900, degrees));
            LogitechStatus = $"HID++ aperture confirmed at {LogitechApplied} degrees";
            return true;
        }
        var protocols = string.Join(", ", LogitechProtocols(hint));
        LogitechStatus = $"No confirmed Logitech hardware range provider; protocols=[{protocols}]";
        Log.Write("[WHEEL HID] " + LogitechStatus);
        return false;
    }

    static bool SendClassic(byte[] cmd)
    {
        var ok = false;
        foreach (var d in LogitechDevices())
        {
            if (!ClassicAutocenterPids.Contains(d.ProductId)) continue;
            var report = new byte[cmd.Length + 1];
            Array.Copy(cmd, 0, report, 1, cmd.Length);
            ok |= WriteReport(d.Path, report);
        }
        return ok;
    }

    /// <summary>Hardware autocenter spring, 0 (off) to 1 (max), with the lg4ff driver's force math.</summary>
    public static bool SetLogitechAutocenter(double strength)
    {
        strength = Math.Max(0, Math.Min(1, strength));
        if (strength <= 0) return SendClassic(new byte[] { 0xf5, 0, 0, 0, 0, 0, 0 });
        long magnitude = (long)(strength * 0xFFFF);
        long a, b;
        if (magnitude <= 0xaaaa)
        {
            a = 0x0c * magnitude;
            b = 0x80 * magnitude;
        }
        else
        {
            a = (0x0c * 0xaaaa) + 0x06 * (magnitude - 0xaaaa);
            b = (0x80 * 0xaaaa) + 0xff * (magnitude - 0xaaaa);
        }
        a >>= 1;
        var fa = (byte)Math.Max(0, Math.Min(0xff, a / 0xaaaa));
        var fb = (byte)Math.Max(0, Math.Min(0xff, b / 0xaaaa));
        var r1 = SendClassic(new byte[] { 0xfe, 0x0d, fa, fa, fb, 0, 0 });
        var r2 = SendClassic(new byte[] { 0x14, 0, 0, 0, 0, 0, 0 });
        return r1 && r2;
    }

    // ---- MOZA ----

    static IntPtr _moza;
    static string _mozaDir = "", _mozaError = "";
    static DateTime _mozaCheckedAt;
    static readonly object MozaLock = new();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void VoidFn();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetAngleFn(int limit, int game);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetAngleFn(out int limit, out int game, out int err);

    static SetAngleFn? _setAngle;
    static GetAngleFn? _getAngle;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);

    static readonly string[] MozaErrors =
    {
        "NORMAL", "NOINSTALLSDK", "NODEVICES", "OUTOFRANGE", "PARAMETERERR", "COLLECTIONCYCLEDATALOSS",
        "CREATEFFECTERR", "ENCODINGFAILED", "FFBERR", "FIRMWARETOOOLD", "PITHOUSENOTREADY",
    };

    static string MozaError(int code) => code >= 0 && code < MozaErrors.Length ? MozaErrors[code] : "ERROR_" + code;

    static IEnumerable<string> MozaDirs()
    {
        var env = Environment.GetEnvironmentVariable("TRUEAXIS_MOZA_SDK_DIR");
        if (!string.IsNullOrEmpty(env)) yield return env!;
        yield return Paths.SelfDir;
        foreach (var root in new[] { "ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA", "PROGRAMDATA" })
        {
            var r = Environment.GetEnvironmentVariable(root);
            if (string.IsNullOrEmpty(r)) continue;
            foreach (var rel in new[] { "MOZA Pit House", "MOZA Racing", @"MOZA Racing\MOZA Pit House", "MOZA", @"MOZA\MOZA Pit House" })
                yield return Path.Combine(r, rel);
        }
    }

    static bool LoadMoza(bool forceRetry)
    {
        lock (MozaLock)
        {
            if (_moza != IntPtr.Zero) return true;
            // Loading the SDK starts Pit House, which then holds the serial port for good
            if (!PitHouseRunning())
            {
                _mozaError = "MOZA Pit House is not running";
                return false;
            }
            if (!forceRetry && _mozaError.Length > 0 && (DateTime.UtcNow - _mozaCheckedAt).TotalSeconds < 15) return false;
            _mozaCheckedAt = DateTime.UtcNow;
            string? dir = MozaDirs().FirstOrDefault(d => File.Exists(Path.Combine(d, "MOZA_API_C.dll")) && File.Exists(Path.Combine(d, "MOZA_SDK.dll")));
            try
            {
                if (dir == null)
                {
                    // The SDK ships inside TrueAxis; unpack it the first time a MOZA base is used
                    Paths.Unpack("moza", "MOZA_SDK.dll");
                    dir = Path.GetDirectoryName(Paths.Unpack("moza", "MOZA_API_C.dll"))!;
                }
                // LOAD_WITH_ALTERED_SEARCH_PATH: MOZA_API_C.dll finds MOZA_SDK.dll next to itself
                var h = LoadLibraryExW(Path.Combine(dir, "MOZA_API_C.dll"), IntPtr.Zero, 0x8);
                if (h == IntPtr.Zero) throw new InvalidOperationException("MOZA SDK could not be loaded");
                var install = Marshal.GetDelegateForFunctionPointer<VoidFn>(GetProcAddress(h, "installMozaSDK_C"));
                _setAngle = Marshal.GetDelegateForFunctionPointer<SetAngleFn>(GetProcAddress(h, "setMotorLimitAngle_C"));
                _getAngle = Marshal.GetDelegateForFunctionPointer<GetAngleFn>(GetProcAddress(h, "getMotorLimitAngle_C"));
                try { install(); } catch { }
                _moza = h;
                _mozaDir = dir;
                _mozaError = "";
                Log.Write("[MOZA SDK] Loaded from " + dir);
                return true;
            }
            catch (Exception e)
            {
                _mozaDir = dir ?? "";
                _mozaError = e.Message;
                return false;
            }
        }
    }

    public static bool MozaReady() => MozaPorts().Length > 0 || LoadMoza(false);

    // Pit House serial protocol as documented by boxflat: 7E len group device id payload checksum; the base (device 19) also answers for the rim
    const byte BaseRead = 40, BaseWrite = 41, BaseLimit = 1, BaseSpring = 9, BaseMaxAngle = 23, RimRead = 64, RimWrite = 63, RimLive = 65;

    static string[] MozaPorts()
    {
        var present = SerialPort.GetPortNames();
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb == null) return new string[0];
        return usb.GetSubKeyNames()
            .Where(k => k.StartsWith("VID_346E", StringComparison.OrdinalIgnoreCase))
            .SelectMany(k =>
            {
                using var dev = usb.OpenSubKey(k);
                return dev?.GetSubKeyNames().Select(i => Registry.GetValue($@"{dev.Name}\{i}\Device Parameters", "PortName", null) as string).ToList()
                    ?? new List<string?>();
            })
            .Where(p => p != null && present.Contains(p)).Select(p => p!).Distinct().ToArray();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] static extern bool SetCommTimeouts(SafeFileHandle h, int[] timeouts);
    [DllImport("kernel32.dll")] static extern bool PurgeComm(SafeFileHandle h, uint flags);

    // A plain handle instead of SerialPort, whose SerialStream finalizer can crash the app; the base is USB CDC and needs no line settings
    static FileStream OpenMozaPort(string name)
    {
        var h = CreateFileW(@"\\.\" + name, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException($"{name} is busy or gone", Marshal.GetHRForLastWin32Error());
        // Reads return what has arrived, waiting at most 300 ms for the first byte
        SetCommTimeouts(h, new[] { -1, -1, 300, 0, 300 });
        return new FileStream(h, FileAccess.ReadWrite, 1);
    }

    static byte[] Take(Stream s, int n)
    {
        var b = new byte[n];
        for (var i = 0; i < n;)
        {
            var k = s.Read(b, i, n - i);
            if (k == 0) throw new TimeoutException("no reply from the wheelbase");
            i += k;
        }
        return b;
    }

    static void MozaSend(FileStream p, byte group, byte[] id, byte[] payload)
    {
        var f = new byte[] { 0x7E, (byte)(id.Length + payload.Length), group, 19 }.Concat(id).Concat(payload).Append((byte)0).ToArray();
        f[f.Length - 1] = MozaSum(f, f.Length - 1);
        PurgeComm(p.SafeFileHandle, 0x8);
        p.Write(f, 0, f.Length);
    }

    /// <summary>The reply's value bytes, empty when the base does not know the setting.</summary>
    static byte[] MozaCmd(FileStream p, byte group, byte[] id, byte[] payload)
    {
        MozaSend(p, group, id, payload);
        var end = DateTime.UtcNow.AddMilliseconds(600);
        // The base also streams log frames, so skip everything but the matching reply
        while (DateTime.UtcNow < end)
        {
            if (Take(p, 1)[0] != 0x7E) continue;
            var len = Take(p, 1)[0];
            var r = new byte[] { 0x7E, len }.Concat(Take(p, len + 3)).ToArray();
            if (r[2] != (group | 0x80) || r[3] != 0x31 || r[r.Length - 1] != MozaSum(r, r.Length - 1)) continue;
            if (len < id.Length) return new byte[0];
            if (r.Skip(4).Take(id.Length).SequenceEqual(id)) return r.Skip(4 + id.Length).Take(len - id.Length).ToArray();
        }
        throw new TimeoutException("no reply from the wheelbase");
    }

    static byte MozaSum(byte[] f, int n)
    {
        var s = 13;
        for (var i = 0; i < n; i++) s += f[i];
        return (byte)s;
    }

    static byte[] Bytes(int value, int size) => Enumerable.Range(0, size).Select(i => (byte)(value >> 8 * (size - 1 - i))).ToArray();

    static int? MozaRead(FileStream p, byte group, byte[] id, int size)
    {
        var r = MozaCmd(p, group, id, new byte[size]);
        return r.Length == 0 ? null : r.Aggregate(0, (a, b) => a << 8 | b);
    }

    static int? MozaSet(FileStream p, byte group, byte[] id, int size, int value)
    {
        // Every write lands in flash, so only write when the device differs
        var held = MozaRead(p, group, id, size);
        if (held == null || held == value) return held;
        MozaCmd(p, group == BaseRead ? BaseWrite : RimWrite, id, Bytes(value, size));
        return MozaRead(p, group, id, size);
    }

    static int? MozaSet(FileStream p, byte id, int value) => MozaSet(p, BaseRead, new[] { id }, 2, value);

    static readonly object PortLock = new();
    static FileStream? _mozaPort;
    static string _mozaPortName = "";
    static int _mozaLedMask = -1;
    static DateTime _mozaLedCheckAt;

    static bool PitHouseRunning()
    {
        var processes = Process.GetProcessesByName("MOZA Pit House");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    static void CloseMozaPort()
    {
        _mozaPort?.Dispose();
        _mozaPort = null;
        _mozaLedMask = -1;
    }

    static bool OnMozaPort(Func<FileStream, string, bool> work, bool keepOpen = false)
    {
        lock (PortLock)
        {
            if (PitHouseRunning())
            {
                CloseMozaPort();
                return false;
            }
            var shared = _mozaPort != null;
            foreach (var name in shared ? new[] { _mozaPortName } : MozaPorts())
            {
                try
                {
                    _mozaPort ??= OpenMozaPort(name);
                    _mozaPortName = name;
                    return work(_mozaPort, name);
                }
                catch (Exception e) when (e is IOException or TimeoutException)
                {
                    MozaStatus = $"MOZA {name}: {e.Message}";
                    CloseMozaPort();
                }
                finally
                {
                    if (!shared && !keepOpen) CloseMozaPort();
                }
            }
        }
        return false;
    }

    static bool SetMozaSerial(int degrees) => OnMozaPort((p, name) =>
    {
        // Serial angles are whole degrees per side. Round up so mapping can cover the requested travel.
        var half = (degrees + 1) / 2;
        var game = MozaSet(p, BaseMaxAngle, half) * 2;
        var limit = MozaSet(p, BaseLimit, half) * 2;
        MozaApplied = game > 0 ? game : limit > 0 ? limit : null;
        var ok = limit == half * 2 && (game == null || game == limit);
        MozaStatus = ok ? $"MOZA range set to {limit} degrees on {name}" : $"MOZA range mismatch: requested {degrees}, readback {limit}/{game}";
        return ok;
    });

    static readonly byte[] RimLightMode = { 4 };

    // Read group, id and raw range per setting, in the order of Backend.EffectNames
    static readonly (byte Group, byte[] Id, int Min, int Max)[] MozaEffects =
    {
        (BaseRead, new byte[] { 7 }, 0, 1000), (BaseRead, new byte[] { 8 }, 0, 1000),
        (BaseRead, new byte[] { 4 }, 1000, 5000), (BaseRead, new byte[] { 10 }, 0, 2000),
        (BaseRead, new byte[] { 2 }, 0, 1000), (BaseRead, new byte[] { 18 }, 0, 100), (BaseRead, new byte[] { 13 }, 0, 1),
        // Light mode 1 RPM, 2 off, 3 always on; brightness 0 to 15
        (RimRead, RimLightMode, 1, 3), (RimRead, new byte[] { 20, 0 }, 0, 15),
    };

    public static int MozaEffectCount => MozaEffects.Length;

    /// <summary>Sets each effect to its 0 to 1 value, or only reads it where the value is null. Returns what the wheel holds, null where it lacks the setting.</summary>
    public static double?[]? SetMozaEffects(double?[] values)
    {
        double?[]? held = null;
        OnMozaPort((p, _) =>
        {
            held = MozaEffects.Select((e, i) =>
            {
                var size = e.Group == BaseRead ? 2 : 1;
                int? raw;
                try { raw = values[i] is { } v ? MozaSet(p, e.Group, e.Id, size, (int)Math.Round(e.Min + v * (e.Max - e.Min))) : MozaRead(p, e.Group, e.Id, size); }
                catch (TimeoutException) { raw = null; }
                return raw is { } r ? Math.Max(0, Math.Min(1, (r - e.Min) / (double)(e.Max - e.Min))) : (double?)null;
            }).ToArray();
            return true;
        });
        return held;
    }

    static readonly byte[] LiveLeds = { 0xFD, 0xDE };

    public static void SetMozaLeds(int mask)
    {
        if (!Monitor.TryEnter(PortLock)) return;
        try
        {
            var now = DateTime.UtcNow;
            if (_mozaLedMask == mask)
            {
                if (now < _mozaLedCheckAt) return;
                _mozaLedCheckAt = now.AddMilliseconds(250);
                if (PitHouseRunning() || !SerialPort.GetPortNames().Contains(_mozaPortName)) CloseMozaPort();
                return;
            }
            if (_mozaPort == null && now < _mozaLedCheckAt) return;
            var sent = OnMozaPort((p, _) =>
            {
                MozaSend(p, RimLive, LiveLeds, Bytes(mask, 4));
                return true;
            }, keepOpen: true);
            _mozaLedCheckAt = now.AddMilliseconds(sent ? 250 : 1000);
            if (sent) _mozaLedMask = mask;
        }
        finally
        {
            Monitor.Exit(PortLock);
        }
    }

    public static void StopMozaLeds()
    {
        lock (PortLock)
        {
            try
            {
                if (_mozaPort != null && _mozaLedMask != 0)
                    OnMozaPort((p, _) =>
                    {
                        MozaSend(p, RimLive, LiveLeds, new byte[4]);
                        return true;
                    });
            }
            finally
            {
                CloseMozaPort();
                _mozaLedCheckAt = default;
            }
        }
    }

    /// <summary>Fills the shift lights one by one so they can be checked, then restores the light mode.</summary>
    public static bool TestMozaLights() => OnMozaPort((p, _) =>
    {
        if (MozaRead(p, RimRead, RimLightMode, 1) is not { } mode) return false;
        _mozaLedMask = -1;
        MozaSet(p, RimRead, RimLightMode, 1, 1);
        for (var i = 1; i <= 10; i++)
        {
            MozaSend(p, RimLive, LiveLeds, Bytes((1 << i) - 1, 4));
            Thread.Sleep(90);
        }
        Thread.Sleep(1200);
        MozaSend(p, RimLive, LiveLeds, new byte[4]);
        MozaSet(p, RimRead, RimLightMode, 1, mode);
        return true;
    });

    /// <summary>The base's own wheel spring, 0 to 1. Needs the serial port, so not while Pit House runs.</summary>
    public static bool SetMozaSpring(double strength) => OnMozaPort((p, _) =>
    {
        var v = (int)Math.Round(strength * 1000);
        return MozaSet(p, BaseSpring, v) == v;
    });

    public static string MozaSdkStatus() =>
        _moza != IntPtr.Zero ? $"MOZA SDK ready ({_mozaDir})" : _mozaError.Length > 0 ? _mozaError : "MOZA SDK not checked";

    public static bool SetMozaRange(int degrees)
    {
        MozaApplied = null;
        var target = Math.Max(10, Math.Min(2000, degrees));
        // The SDK only works while Pit House runs, and then Pit House holds the serial port
        if (SetMozaSerial(target)) return true;
        if (MozaApplied != null) return false;
        if (!LoadMoza(true))
        {
            MozaStatus = "MOZA SDK unavailable: " + MozaSdkStatus();
            return false;
        }
        try
        {
            var err = _setAngle!(target, target);
            if (err == 0) Thread.Sleep(50);
            _getAngle!(out var limit, out var game, out var readErr);
            if (readErr == 0)
                MozaApplied = game > 0 ? game : limit > 0 ? limit : null;
            if (err != 0)
            {
                MozaStatus = "MOZA SDK set range failed: " + MozaError(err);
                return false;
            }
            if (MozaApplied == null)
            {
                MozaApplied = target;
                MozaStatus = $"MOZA hardware range command accepted: {target} degrees (readback unavailable: {MozaError(readErr)})";
                return true;
            }
            if (MozaApplied != target || (limit > 0 && limit != target))
            {
                MozaStatus = $"MOZA SDK range mismatch: requested {target} degrees, readback {limit}/{game}";
                return false;
            }
            MozaStatus = $"MOZA hardware range command accepted: {target} degrees (readback {limit}/{game})";
            return true;
        }
        catch (Exception e)
        {
            MozaStatus = "MOZA SDK range command failed: " + e.Message;
            return false;
        }
    }

    // ---- reports ----

    static string Hex(int v) => "0x" + v.ToString("x4");

    static string PathHash(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        using var sha = SHA256.Create();
        var h = sha.ComputeHash(Encoding.UTF8.GetBytes(path));
        return BitConverter.ToString(h).Replace("-", "").ToLowerInvariant().Substring(0, 16);
    }

    /// <summary>HID metadata for a report, without raw device paths or serial numbers.</summary>
    public static JObj Summary(HidInfo d)
    {
        var vendor = VendorLabel(d);
        var o = new JObj
        {
            ["name"] = d.Name.Length > 0 ? d.Name : d.Product,
            ["manufacturer"] = d.Manufacturer,
            ["productString"] = d.Product,
            ["vendor"] = Hex(d.VendorId),
            ["product"] = Hex(d.ProductId),
            ["brand"] = vendor,
            ["knownModel"] = KnownProducts.TryGetValue((d.VendorId, d.ProductId), out var m) ? m : "",
        };
        o["interface"] = d.Interface < 0 ? null : (long)d.Interface;
        o["usagePage"] = Hex(d.UsagePage);
        o["usageId"] = Hex(d.Usage);
        o["usage"] = $"{Hex(d.UsagePage)}:{Hex(d.Usage)}";
        o["release"] = Hex(d.Release);
        o["protocol"] = d.Protocol.Length > 0 ? d.Protocol : "unknown";
        o["supportKind"] = d.SupportKind.Length > 0 ? d.SupportKind : SupportKind(vendor, d.ProductId);
        o["pathHash"] = PathHash(d.Path);
        o["matchReason"] = d.MatchReason;
        return o;
    }
}
