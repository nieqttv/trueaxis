using System;
using System.IO;
using Microsoft.Win32;

namespace TrueAxis.Core;

/// <summary>Start with Windows through the per-user Run key, the same value name and arguments 4.x used.</summary>
public static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = Paths.AppName;

    static string Command(bool minimized) => $"\"{Paths.Self}\" --startup" + (minimized ? " --minimized" : "");

    // 4.x also wrote a Startup folder shortcut; next to the Run key that started a second copy
    static string LegacyShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Name + ".lnk");

    public static bool Enable(bool minimized)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(Name, Command(minimized));
            RemoveLegacy();
            return true;
        }
        catch (Exception e)
        {
            Log.Write("Auto-start: " + e.Message);
            return false;
        }
    }

    public static bool Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(Name, throwOnMissingValue: false);
            RemoveLegacy();
            return true;
        }
        catch (Exception e)
        {
            Log.Write("Auto-start: " + e.Message);
            return false;
        }
    }

    static void RemoveLegacy()
    {
        try
        {
            if (File.Exists(LegacyShortcut)) File.Delete(LegacyShortcut);
        }
        catch { }
    }
}
