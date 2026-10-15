using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TrueAxis.Engine;

public sealed record Profile(string Name, int Steer, int Gas, int Brake, string Desc);

/// <summary>Profiles, device detection and output names, unchanged from TrueAxis 4.8.</summary>
public static class Profiles
{
    public const string Default = "Logitech G29 (Standard)";
    public const int DefaultWheelMaxRange = 1080;
    public const int MaxSteeringRangeSetting = 2520;

    public static readonly Profile[] All =
    {
        new("Logitech G29 (Standard)", 0, 2, 3, "Recommended first choice for G29"),
        new("Logitech G29 (Alt Mode)", 0, 1, 2, "Use if Gas/Brake inputs are swapped"),
        new("Logitech G920 / G923", 0, 1, 2, "Standard Xbox-layout wheels"),
        new("Logitech Pro Racing Wheel", 0, 1, 2, "Logitech direct drive wheel layout"),
        new("Driving Force GT", 0, 1, 2, "Legacy Logitech wheels"),
        new("Logitech G27", 0, 2, 3, "Classic G27 axis mapping"),
        new("PlayStation 4/5 (Standard)", 0, 5, 4, "Steer: L-Stick, Gas: R2, Brake: L2"),
        new("PlayStation 4/5 (Alt Mode)", 0, 4, 3, "Use if triggers are reversed"),
        new("PlayStation (DirectInput)", 0, 2, 5, "Raw DirectInput mode"),
        new("MOZA (Standard)", 0, 1, 2, "MOZA R-series direct drive wheels"),
        new("MOZA (Alt Pedals)", 0, 2, 3, "MOZA layout if pedals appear on separate axes"),
        new("Fanatec (Standard)", 0, 1, 2, "Yellow compatibility mode"),
        new("Fanatec (Alt 1)", 0, 2, 3, "Alternative axis configuration"),
        new("Fanatec (Alt 2)", 0, 4, 5, "Common on CSL DD bases"),
        new("Fanatec (Alt 3)", 0, 5, 6, "Higher axis pedal mapping"),
        new("Direct Drive Wheel (Standard)", 0, 1, 2, "Simucube, Simagic, Asetek, VRS, Cammus"),
        new("Direct Drive Wheel (Alt Pedals)", 0, 2, 3, "Direct-drive layout if pedals are on alt axes"),
        new("Thrustmaster T300/T150", 0, 1, 2, "Standard Thrustmaster mapping"),
        new("Thrustmaster T-GT / T248", 0, 2, 1, "Newer generation wheels"),
        new("Thrustmaster (Combined)", 0, 1, 1, "Combined pedal axis mode"),
        new("PXN / Hori Wheel", 0, 1, 2, "Budget DirectInput wheels"),
        new("Generic Gamepad (Xbox/XInput)", 0, 5, 4, "Standard Xbox controller layout"),
        new("Generic Wheel (DirectInput)", 0, 1, 2, "Universal DirectInput wheels"),
        new("Combined Pedals Mode", 0, 1, 1, "Single axis for Gas/Brake"),
    };

    static readonly Dictionary<string, Profile> ByName = All.ToDictionary(p => p.Name);

    public static bool Exists(string name) => ByName.ContainsKey(name);
    public static Profile Get(string name) => ByName.TryGetValue(name ?? "", out var p) ? p : ByName[Default];

    /// <summary>Steer, gas and brake axis numbers; a chosen steering axis replaces the profile's.</summary>
    public static int[] Axes(string profile, int steeringAxis)
    {
        var p = Get(profile);
        return new[] { steeringAxis >= 0 ? steeringAxis : p.Steer, p.Gas, p.Brake };
    }

    static readonly Dictionary<string, int> ProfileMaxRange = new()
    {
        ["Logitech G29 (Standard)"] = 900,
        ["Logitech G29 (Alt Mode)"] = 900,
        ["Logitech G920 / G923"] = 900,
        ["Logitech Pro Racing Wheel"] = 1080,
        ["Driving Force GT"] = 900,
        ["Logitech G27"] = 900,
        ["MOZA (Standard)"] = 2000,
        ["MOZA (Alt Pedals)"] = 2000,
        ["Fanatec (Standard)"] = 1080,
        ["Fanatec (Alt 1)"] = 1080,
        ["Fanatec (Alt 2)"] = 1080,
        ["Fanatec (Alt 3)"] = 1080,
        ["Direct Drive Wheel (Standard)"] = 2520,
        ["Direct Drive Wheel (Alt Pedals)"] = 2520,
        ["Thrustmaster T300/T150"] = 1080,
        ["Thrustmaster T-GT / T248"] = 1080,
        ["Thrustmaster (Combined)"] = 1080,
        ["PXN / Hori Wheel"] = 900,
        ["Generic Wheel (DirectInput)"] = 1080,
        ["Combined Pedals Mode"] = 1080,
    };

    static readonly (string[] Keys, int Range)[] DeviceMaxRange =
    {
        (new[] { "moza", "r3" }, 2000), (new[] { "moza", "r5" }, 2000), (new[] { "moza", "r9" }, 2000),
        (new[] { "moza", "r12" }, 2000), (new[] { "moza", "r16" }, 2000), (new[] { "moza", "r21" }, 2000),
        (new[] { "moza" }, 2000),
        (new[] { "simucube" }, 2520), (new[] { "simagic" }, 2520), (new[] { "alpha mini" }, 2520), (new[] { "alpha" }, 2520),
        (new[] { "vrs" }, 2520), (new[] { "asetek" }, 2520), (new[] { "la prima" }, 2520), (new[] { "forte" }, 2520),
        (new[] { "invicta" }, 2520), (new[] { "cammus" }, 2520),
        (new[] { "fanatec", "podium" }, 2520), (new[] { "fanatec", "dd" }, 2520), (new[] { "fanatec" }, 1080),
        (new[] { "t818" }, 1080), (new[] { "t-gt" }, 1080), (new[] { "t300" }, 1080), (new[] { "t500" }, 1080),
        (new[] { "tx racing" }, 900), (new[] { "tmx" }, 900), (new[] { "t150" }, 1080), (new[] { "t248" }, 900),
        (new[] { "thrustmaster" }, 1080), (new[] { "logitech pro" }, 1080),
        (new[] { "g923" }, 900), (new[] { "g920" }, 900), (new[] { "g29" }, 900), (new[] { "g27" }, 900), (new[] { "g25" }, 900),
        (new[] { "driving force gt" }, 900), (new[] { "driving force pro" }, 900),
        (new[] { "hori" }, 270), (new[] { "pxn" }, 900),
    };

    public static readonly HashSet<string> LogitechHidProfiles = new()
    {
        "Logitech G29 (Standard)", "Logitech G29 (Alt Mode)", "Logitech G920 / G923", "Driving Force GT", "Logitech G27",
    };

    /// <summary>Best-effort physical rotation of the wheel, the upper end of the steering range slider.</summary>
    public static int MaxSteeringRange(string device, string profile)
    {
        var hay = ((device ?? "") + " " + (profile ?? "")).ToLowerInvariant();
        foreach (var (keys, range) in DeviceMaxRange)
            if (keys.All(hay.Contains)) return range;
        return ProfileMaxRange.TryGetValue(profile ?? "", out var r) ? r : DefaultWheelMaxRange;
    }

    static readonly (string[] Keys, string Profile)[] DevicePatterns =
    {
        (new[] { "g29" }, "Logitech G29 (Standard)"),
        (new[] { "g920", "g923" }, "Logitech G920 / G923"),
        (new[] { "logitech pro" }, "Logitech Pro Racing Wheel"),
        (new[] { "g27" }, "Logitech G27"),
        (new[] { "g25" }, "Logitech G27"),
        (new[] { "driving force gt", "dfgt" }, "Driving Force GT"),
        (new[] { "moza" }, "MOZA (Standard)"),
        (new[] { "simucube" }, "Direct Drive Wheel (Standard)"),
        (new[] { "simagic" }, "Direct Drive Wheel (Standard)"),
        (new[] { "asetek" }, "Direct Drive Wheel (Standard)"),
        (new[] { "la prima" }, "Direct Drive Wheel (Standard)"),
        (new[] { "forte" }, "Direct Drive Wheel (Standard)"),
        (new[] { "invicta" }, "Direct Drive Wheel (Standard)"),
        (new[] { "vrs" }, "Direct Drive Wheel (Standard)"),
        (new[] { "cammus" }, "Direct Drive Wheel (Standard)"),
        (new[] { "dualsense", "ps5", "playstation 5" }, "PlayStation 4/5 (Standard)"),
        (new[] { "dualshock", "ps4", "playstation 4" }, "PlayStation 4/5 (Standard)"),
        (new[] { "wireless controller" }, "PlayStation 4/5 (Standard)"),
        (new[] { "fanatec" }, "Fanatec (Standard)"),
        (new[] { "csl" }, "Fanatec (Standard)"),
        (new[] { "clubsport" }, "Fanatec (Standard)"),
        (new[] { "t300" }, "Thrustmaster T300/T150"),
        (new[] { "t150" }, "Thrustmaster T300/T150"),
        (new[] { "tmx" }, "Thrustmaster T300/T150"),
        (new[] { "tx racing" }, "Thrustmaster T300/T150"),
        (new[] { "t500" }, "Thrustmaster T300/T150"),
        (new[] { "t818" }, "Thrustmaster T300/T150"),
        (new[] { "t-gt" }, "Thrustmaster T-GT / T248"),
        (new[] { "t248" }, "Thrustmaster T-GT / T248"),
        (new[] { "thrustmaster" }, "Thrustmaster T300/T150"),
        (new[] { "pxn" }, "PXN / Hori Wheel"),
        (new[] { "hori racing wheel", "hori wheel", "racing wheel apex" }, "PXN / Hori Wheel"),
        (new[] { "drivefx", "wheel" }, "Generic Wheel (DirectInput)"),
        (new[] { "xbox", "xinput" }, "Generic Gamepad (Xbox/XInput)"),
    };

    public static readonly string[] WheelNameTokens =
    {
        "wheel", "racing", "steering", "g29", "g920", "g923", "g27", "g25",
        "driving force", "thrustmaster", "t300", "t150", "t248", "t500",
        "t818", "t-gt", "tmx", "moza", "fanatec", "csl", "clubsport",
        "podium", "simucube", "simagic", "asetek", "vrs", "cammus", "pxn",
        "hori racing", "hori wheel", "racing wheel apex", "momo",
    };

    public static readonly string[] GamepadNameTokens =
    {
        "xbox", "controller", "gamepad", "dualsense", "dualshock",
        "8bitdo", "stadia", "wireless controller", "game sir", "gamesir", "horipad",
    };

    /// <summary>The profile a device name suggests, or null. Plain gamepads get the Xbox layout.</summary>
    public static string? Detect(string deviceName)
    {
        var n = (deviceName ?? "").ToLowerInvariant();
        if (GamepadNameTokens.Any(n.Contains) && !WheelNameTokens.Any(n.Contains)) return "Generic Gamepad (Xbox/XInput)";
        foreach (var (keys, profile) in DevicePatterns)
            if (keys.Any(n.Contains)) return profile;
        return null;
    }

    static readonly Dictionary<string, Dictionary<string, string>> DefaultButtons = new()
    {
        ["dualsense"] = Map("X (Square)", "A (Cross)", "B (Circle)", "Y (Triangle)", "LB (L1)", "RB (R1)", "LB (L1)", "RB (R1)",
            "Back (Share)", "Start (Options)", "LThumb (L3)", "RThumb (R3)", "Guide (PS)", "DPad Left", "DPad Up", "DPad Right", "DPad Down"),
        ["dualshock"] = Map("X (Square)", "A (Cross)", "B (Circle)", "Y (Triangle)", "LB (L1)", "RB (R1)", "LB (L1)", "RB (R1)",
            "Back (Share)", "Start (Options)", "LThumb (L3)", "RThumb (R3)", "Guide (PS)", "DPad Up", "DPad Left", "DPad Down", "DPad Right"),
        ["wireless controller"] = Map("X (Square)", "A (Cross)", "B (Circle)", "Y (Triangle)", "LB (L1)", "RB (R1)", "LB (L1)", "RB (R1)",
            "Back (Share)", "Start (Options)", "LThumb (L3)", "RThumb (R3)", "Guide (PS)", "DPad Up", "DPad Left", "DPad Down", "DPad Right"),
        ["xbox 360"] = Map("A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)", "Guide (PS)"),
        ["xbox"] = Map("A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)"),
        ["g29"] = Map("X (Square)", "B (Circle)", "A (Cross)", "Y (Triangle)", "RB (R1)", "LB (L1)", "RThumb (R3)", "LThumb (L3)",
            "Back (Share)", "Start (Options)", "Guide (PS)", "RThumb (R3)", "LThumb (L3)"),
        ["g920"] = Map("A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)"),
        ["g923"] = Map("A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)"),
        ["g27"] = Map("X (Square)", "B (Circle)", "A (Cross)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)"),
        ["thrustmaster"] = Map("A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)", "Guide (PS)"),
        ["fanatec"] = Map("A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)"),
    };

    static Dictionary<string, string> Map(params string[] outputs)
    {
        var d = new Dictionary<string, string>();
        for (var i = 0; i < outputs.Length; i++) d[i.ToString()] = outputs[i];
        return d;
    }

    static readonly Regex GameSirG7 = new(@"game\s*sir[\s_-]*g7\b", RegexOptions.Compiled);

    /// <summary>The default button mapping for a device, or null when no default is known.</summary>
    public static Dictionary<string, string>? DefaultButtonsFor(string deviceName)
    {
        // rlm2c's Trackmania setup: left click accelerates, right click brakes, the key under Esc pauses
        if (deviceName == MouseInput.DeviceName)
            return new Dictionary<string, string>
            {
                ["0"] = RightTrigger,
                ["1"] = LeftTrigger,
                [(MouseInput.KeyBase + 0xC0).ToString()] = PauseMouse,
            };
        var n = (deviceName ?? "").ToLowerInvariant();
        string? key =
            n.Contains("dualsense") ? "dualsense" :
            n.Contains("dualshock") ? "dualshock" :
            n.Contains("wireless controller") ? "wireless controller" :
            n.Contains("xbox 360") ? "xbox 360" :
            n.Contains("xbox") || n.Contains("xinput") || GameSirG7.IsMatch(n) ? "xbox" :
            n.Contains("g29") ? "g29" :
            n.Contains("g920") ? "g920" :
            n.Contains("g923") ? "g923" :
            n.Contains("g27") ? "g27" :
            n.Contains("thrustmaster") || n.Contains("t300") || n.Contains("t150") ? "thrustmaster" :
            n.Contains("fanatec") || n.Contains("csl") || n.Contains("clubsport") ? "fanatec" :
            null;
        return key == null ? null : new Dictionary<string, string>(DefaultButtons[key]);
    }

    // ---- outputs ----

    public const string Disabled = "DISABLED";
    public const string XboxHeader = "--- XBOX BUTTONS ---";
    public const string KeyHeader = "--- KEYBOARD KEYS ---";
    public const string MouseHeader = "--- MOUSE ---";
    public const string RightTrigger = "RT (R2)";
    public const string LeftTrigger = "LT (L2)";
    public const string SteerLeft = "Steer Left";
    public const string SteerRight = "Steer Right";
    public const string PauseMouse = "Pause mouse";
    public const string CenterMouse = "Center mouse";

    /// <summary>Outputs that are not a button bit or a key: full triggers, full lock, and the mouse controls.</summary>
    public enum Special : byte { None, RightTrigger, LeftTrigger, SteerLeft, SteerRight, PauseMouse, CenterMouse }

    public static readonly Dictionary<string, Special> Specials = new()
    {
        [RightTrigger] = Special.RightTrigger,
        [LeftTrigger] = Special.LeftTrigger,
        [SteerLeft] = Special.SteerLeft,
        [SteerRight] = Special.SteerRight,
        [PauseMouse] = Special.PauseMouse,
        [CenterMouse] = Special.CenterMouse,
    };

    public static readonly string[] OutputNames = BuildOutputNames();

    static string[] BuildOutputNames()
    {
        var names = new List<string>
        {
            Disabled, XboxHeader,
            "A (Cross)", "B (Circle)", "X (Square)", "Y (Triangle)", "LB (L1)", "RB (R1)", "Back (Share)", "Start (Options)",
            "LThumb (L3)", "RThumb (R3)", "Guide (PS)", "DPad Up", "DPad Down", "DPad Left", "DPad Right",
            RightTrigger, LeftTrigger, SteerLeft, SteerRight,
            KeyHeader,
            "Key: Space", "Key: Enter", "Key: Shift", "Key: Ctrl", "Key: Alt", "Key: Tab", "Key: Esc",
        };
        for (var d = 0; d <= 9; d++) names.Add("Key: " + d);
        for (var c = 'A'; c <= 'Z'; c++) names.Add("Key: " + c);
        for (var f = 1; f <= 12; f++) names.Add("Key: F" + f);
        names.AddRange(new[] { "Key: Up Arrow", "Key: Down Arrow", "Key: Left Arrow", "Key: Right Arrow" });
        names.AddRange(new[] { MouseHeader, PauseMouse, CenterMouse });
        return names.ToArray();
    }

    /// <summary>XUSB button bits for the Xbox outputs (Guide is the 0x0400 bit of the XUSB report).</summary>
    public static readonly Dictionary<string, ushort> XboxBits = new()
    {
        ["A (Cross)"] = 0x1000,
        ["B (Circle)"] = 0x2000,
        ["X (Square)"] = 0x4000,
        ["Y (Triangle)"] = 0x8000,
        ["LB (L1)"] = 0x0100,
        ["RB (R1)"] = 0x0200,
        ["Back (Share)"] = 0x0020,
        ["Start (Options)"] = 0x0010,
        ["LThumb (L3)"] = 0x0040,
        ["RThumb (R3)"] = 0x0080,
        ["Guide (PS)"] = 0x0400,
        ["DPad Up"] = 0x0001,
        ["DPad Down"] = 0x0002,
        ["DPad Left"] = 0x0004,
        ["DPad Right"] = 0x0008,
    };

    /// <summary>Windows virtual-key codes for the keyboard outputs.</summary>
    public static readonly Dictionary<string, ushort> KeyCodes = BuildKeyCodes();

    static Dictionary<string, ushort> BuildKeyCodes()
    {
        var k = new Dictionary<string, ushort>
        {
            ["Key: Space"] = 0x20, ["Key: Enter"] = 0x0D, ["Key: Shift"] = 0x10, ["Key: Ctrl"] = 0x11,
            ["Key: Alt"] = 0x12, ["Key: Tab"] = 0x09, ["Key: Esc"] = 0x1B,
            ["Key: Up Arrow"] = 0x26, ["Key: Down Arrow"] = 0x28, ["Key: Left Arrow"] = 0x25, ["Key: Right Arrow"] = 0x27,
        };
        for (var d = 0; d <= 9; d++) k["Key: " + d] = (ushort)('0' + d);
        for (var c = 'A'; c <= 'Z'; c++) k["Key: " + c] = c;
        for (var f = 1; f <= 12; f++) k["Key: F" + f] = (ushort)(0x70 + f - 1);
        return k;
    }

    public static bool IsHeader(string name) => name == XboxHeader || name == KeyHeader || name == MouseHeader;
}
