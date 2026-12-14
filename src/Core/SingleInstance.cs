using System;
using System.Runtime.InteropServices;

namespace TrueAxis.Core;

/// <summary>A second start asks the running copy to show its window.</summary>
public static class SingleInstance
{
    public static readonly uint ShowMessage = RegisterWindowMessageW(Paths.AppName + ".ShowWindow");

    public static void SignalShow() => PostMessageW((IntPtr)0xffff, ShowMessage, IntPtr.Zero, IntPtr.Zero);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
