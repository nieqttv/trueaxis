using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace TrueAxis.Engine;

/// <summary>One XUSB report: what the virtual Xbox controller shows.</summary>
public struct PadState : IEquatable<PadState>
{
    public ushort Buttons;
    public byte LeftTrigger, RightTrigger;
    public short LeftX, LeftY, RightX, RightY;

    public bool Equals(PadState o) =>
        Buttons == o.Buttons && LeftTrigger == o.LeftTrigger && RightTrigger == o.RightTrigger &&
        LeftX == o.LeftX && LeftY == o.LeftY && RightX == o.RightX && RightY == o.RightY;

    public override bool Equals(object? obj) => obj is PadState p && Equals(p);
    public override int GetHashCode() => Buttons ^ (LeftX << 8) ^ (RightTrigger << 3) ^ LeftTrigger;
}

/// <summary>
/// The virtual Xbox 360 controller on the ViGEm bus. A report is only sent when it differs from the last one,
/// so an idle wheel costs no driver traffic at all.
/// </summary>
public sealed class VirtualPad : IDisposable
{
    static ViGEmClient? _client;
    static readonly object ClientLock = new();

    readonly IXbox360Controller _pad;
    readonly object _gate = new();
    PadState _sent;
    bool _connected;

    VirtualPad(IXbox360Controller pad)
    {
        _pad = pad;
        _pad.AutoSubmitReport = false;
    }

    static ViGEmClient Client()
    {
        lock (ClientLock) return _client ??= new ViGEmClient();
    }

    /// <summary>Whether the ViGEm bus driver is installed and answers.</summary>
    public static bool DriverAvailable()
    {
        try
        {
            Client();
            return true;
        }
        catch
        {
            lock (ClientLock) _client = null;
            return false;
        }
    }

    public static VirtualPad Create()
    {
        var pad = new VirtualPad(Client().CreateXbox360Controller());
        pad._pad.Connect();
        pad._connected = true;
        pad.Send(default, force: true);
        return pad;
    }

    public void Send(PadState s, bool force = false)
    {
        lock (_gate)
        {
            if (!_connected || (!force && s.Equals(_sent))) return;
            _pad.SetButtonsFull(s.Buttons);
            _pad.SetSliderValue(Xbox360Slider.LeftTrigger, s.LeftTrigger);
            _pad.SetSliderValue(Xbox360Slider.RightTrigger, s.RightTrigger);
            _pad.SetAxisValue(Xbox360Axis.LeftThumbX, s.LeftX);
            _pad.SetAxisValue(Xbox360Axis.LeftThumbY, s.LeftY);
            _pad.SetAxisValue(Xbox360Axis.RightThumbX, s.RightX);
            _pad.SetAxisValue(Xbox360Axis.RightThumbY, s.RightY);
            _pad.SubmitReport();
            _sent = s;
        }
    }

    public void Release() => Send(default, force: true);

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_connected) return;
            _connected = false;
            try
            {
                _pad.ResetReport();
                _pad.SubmitReport();
            }
            catch { }
            try { _pad.Disconnect(); } catch { }
        }
    }
}

/// <summary>Keyboard output for buttons mapped to keys. Sends the virtual key with its scan code, as games read either.</summary>
public static class Keys
{
    // Hold count per key, so live input and a macro sharing a key only release it when both let go
    static readonly Dictionary<ushort, int> Down = new();
    static readonly object Gate = new();

    public static void Press(ushort vk) => Send(vk, up: false);
    public static void Release(ushort vk) => Send(vk, up: true);

    static void Send(ushort vk, bool up)
    {
        lock (Gate)
        {
            Down.TryGetValue(vk, out var n);
            if (up && n == 0) return;
            n += up ? -1 : 1;
            if (n == 0) Down.Remove(vk);
            else Down[vk] = n;
            if (n != (up ? 0 : 1)) return;
        }
        var scan = (ushort)MapVirtualKey(vk, 0);
        uint flags = up ? 0x0002u : 0u; // KEYEVENTF_KEYUP
        if (vk is >= 0x21 and <= 0x28) flags |= 0x0001; // KEYEVENTF_EXTENDEDKEY for arrows and navigation keys
        var input = new INPUT
        {
            type = 1,
            ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags },
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Let go of every key TrueAxis is holding.</summary>
    public static void ReleaseAll()
    {
        ushort[] held;
        lock (Gate)
        {
            held = new List<ushort>(Down.Keys).ToArray();
            foreach (var vk in held) Down[vk] = 1;
        }
        foreach (var vk in held) Release(vk);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    // INPUT is a union; its keyboard member is padded to the size of the mouse member
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint code, uint mapType);
}
