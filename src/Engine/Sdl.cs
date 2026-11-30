using System;
using System.Runtime.InteropServices;
using System.Text;

namespace TrueAxis.Engine;

/// <summary>
/// SDL 2.28.4, the same library pygame used in 4.x. Axis and button numbers therefore match every saved
/// profile, button mapping and pedal calibration.
/// </summary>
internal static unsafe class Sdl
{
    const string Lib = "SDL2.dll";

    public const uint INIT_JOYSTICK = 0x00000200;
    public const uint JOYDEVICEADDED = 0x605;
    public const uint JOYDEVICEREMOVED = 0x606;

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_Init(uint flags);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_InitSubSystem(uint flags);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_QuitSubSystem(uint flags);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_Quit();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern int SDL_SetHint(byte* name, byte* value);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr SDL_GetError();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_NumJoysticks();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr SDL_JoystickNameForIndex(int index);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_JoystickOpen(int index);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_JoystickClose(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr SDL_JoystickName(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern ushort SDL_JoystickGetDeviceVendor(int index);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern ushort SDL_JoystickGetVendor(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickInstanceID(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickGetDeviceInstanceID(int index);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickNumAxes(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickNumButtons(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickNumHats(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern short SDL_JoystickGetAxis(IntPtr joystick, int axis);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern byte SDL_JoystickGetButton(IntPtr joystick, int button);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickGetAttached(IntPtr joystick);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_PumpEvents();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void SDL_JoystickUpdate();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_JoystickEventState(int state);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_PollEvent(Event* e);

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    public struct Event
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Timestamp;
        [FieldOffset(8)] public int Which;
    }

    public static void SetHint(string name, string value)
    {
        var n = Encoding.UTF8.GetBytes(name + "\0");
        var v = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* pn = n)
        fixed (byte* pv = v)
            SDL_SetHint(pn, pv);
    }

    public static string Error => Utf8(SDL_GetError());
    public static string NameForIndex(int index) => Branded(Utf8(SDL_JoystickNameForIndex(index)), SDL_JoystickGetDeviceVendor(index));
    public static string Name(IntPtr joystick) => Branded(Utf8(SDL_JoystickName(joystick)), SDL_JoystickGetVendor(joystick));

    // MOZA bases report names like "R3 Racing Wheel and Pedals" without the brand
    static string Branded(string name, ushort vendor) =>
        vendor == Wheel.MozaVid && name.Length > 0 && name.IndexOf("moza", StringComparison.OrdinalIgnoreCase) < 0 ? "MOZA " + name : name;

    static string Utf8(IntPtr p)
    {
        if (p == IntPtr.Zero) return "";
        var b = (byte*)p;
        var n = 0;
        while (b[n] != 0) n++;
        return Encoding.UTF8.GetString(b, n);
    }
}
