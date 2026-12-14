using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TrueAxis.Core;

namespace TrueAxis.Engine;

internal sealed class HidHide
{
    internal record Option(string Text, string Action = "");

    // Shared/HidHideIoctlContract.h: device 0x8001, FILE_READ_DATA, functions 2048 through 2054.
    const uint Apps = 0x80016000, Devices = Apps + 8, Active = Apps + 16, Inverse = Apps + 24;
    readonly Func<uint, byte[]?, byte[]> control;
    readonly string journal;

    internal HidHide(Func<uint, byte[]?, byte[]> control, string journal)
    {
        this.control = control;
        this.journal = journal;
    }

    internal static string Journal => Path.Combine(Paths.Local, "hidhide.undo");
    internal static string Session => Path.Combine(Paths.Local, "hidhide.session");
    static string Preference => Path.Combine(Paths.Local, "hidhide.auto");

    internal static void SetAutomatic(bool enabled)
    {
        if (enabled)
        {
            Directory.CreateDirectory(Paths.Local);
            File.WriteAllText(Preference, "1");
        }
        else File.Delete(Preference);
    }

    internal static Option Check(Joy? selected, Option? apply, bool running)
    {
        if (apply?.Action == "Undo hiding" && !Restore(Journal))
            throw new InvalidOperationException("Close HidHide Configuration Client and retry undo.");
        if (File.Exists(Journal))
            return new("TrueAxis previously hid a wheel permanently. Undo this before using automatic hiding.", "Undo hiding");
        if (apply?.Action == "Turn off") SetAutomatic(false);
        bool enabled = File.Exists(Preference);
        if ((!running || !enabled) && !Restore(Session))
            return new("Wheel may still be hidden. Close HidHide Configuration Client and retry.", "Retry");
        if (enabled)
            return new("TrueAxis hides the selected USB wheel from other apps during emulation. Allowed apps can still read it.", "Turn off");
        using (var driver = Open(@"\\.\HidHide", 0x80000000))
        {
            if (driver.IsInvalid)
                return new("Run TrueAxis setup to install HidHide, then restart Windows. If installed, close HidHide Configuration Client.");
        }
        if (apply?.Action != "Turn on")
            return new("Hide the selected USB wheel from other apps during emulation. The virtual controller stays visible.", "Turn on");
        SetAutomatic(true);
        if (running) Sync(selected);
        return new("Automatic wheel hiding is on. Restart affected games.", "Turn off");
    }

    internal static void Sync(Joy? selected)
    {
        if (!Restore(Session)) throw new InvalidOperationException("Wheel may still be hidden. Retry in Setup.");
        if (selected == null || selected.Virtual || !File.Exists(Preference) || File.Exists(Journal)) return;
        var path = WheelPath(selected);
        var id = UsbInstance(path);
        if (id == null) return;
        using var driver = Open(@"\\.\HidHide", 0x80000000);
        if (driver.IsInvalid) throw new InvalidOperationException("HidHide unavailable. Close its client or restart Windows.");
        var hide = new HidHide((code, data) => Control(driver, code, data), Session);
        var image = new StringBuilder(32768);
        int size = image.Capacity;
        if (!QueryFullProcessImageName(new IntPtr(-1), 1, image, ref size)) throw new Win32Exception();
        hide.Configure(id, image.ToString(), () =>
        {
            using var wheel = Open(path, 0x80000000);
            if (wheel.IsInvalid) throw new InvalidOperationException("TrueAxis could not reopen the wheel.");
        });
    }

    internal static bool RestoreForUninstall() => Restore(Session) && Restore(Journal);

    static bool Restore(string file)
    {
        if (!File.Exists(file)) return true;
        using var driver = Open(@"\\.\HidHide", 0x80000000);
        if (driver.IsInvalid) return false;
        try
        {
            new HidHide((code, data) => Control(driver, code, data), file).Undo();
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception || ex is IOException || ex is InvalidDataException ||
                                   ex is UnauthorizedAccessException || ex is InvalidOperationException)
        {
            return false;
        }
    }

    static byte[] Control(SafeFileHandle driver, uint code, byte[]? input)
    {
        int Call(byte[]? output)
        {
            if (!DeviceIoControl(driver, code, input, input?.Length ?? 0, output, output?.Length ?? 0, out int n, IntPtr.Zero))
                throw new Win32Exception();
            return n;
        }

        if (input != null)
        {
            Call(null);
            return Array.Empty<byte>();
        }
        var data = new byte[code == Active || code == Inverse ? 1 : Call(null)];
        if (data.Length > 0 && Call(data) != data.Length) throw new InvalidDataException();
        return data;
    }

    internal void Configure(string id, string image, Action verify)
    {
        if (Flag(Inverse)) throw new InvalidOperationException("HidHide uses inverse mode. Manage this wheel in HidHide Configuration Client.");
        var devices = List(Devices);
        if (Contains(devices, id)) throw new InvalidOperationException("This wheel is already listed in HidHide. Manage it there.");
        bool enable = !Flag(Active);
        if (enable && devices.Count > 0)
            throw new InvalidOperationException("Enabling HidHide would hide other devices. Review them in HidHide Configuration Client.");
        var apps = List(Apps);
        bool add = !Contains(apps, image);
        if (add && devices.Count > 0)
            throw new InvalidOperationException("Wheel left visible. Allowing TrueAxis would expose other hidden devices.");

        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        var pending = journal + ".tmp";
        using (var file = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using var writer = new StreamWriter(file);
            writer.WriteLine(id);
            writer.WriteLine(add ? image : "");
            writer.WriteLine(enable ? "1" : "0");
            writer.Flush();
            file.Flush(true);
        }
        File.Move(pending, journal);
        try
        {
            if (add) Write(Apps, apps, image);
            Write(Devices, devices, id);
            if (enable) SetActive(true);
            verify();
        }
        catch
        {
            Undo();
            throw new InvalidOperationException("Hiding failed. Changes were undone. Check HidHide and reconnect the wheel.");
        }
    }

    string[] ReadUndo()
    {
        var lines = File.ReadAllLines(journal);
        if (lines.Length != 3 || !lines[0].StartsWith(@"HID\VID_") ||
            (lines[1] != "" && !lines[1].StartsWith(@"\Device\")) || (lines[2] != "0" && lines[2] != "1"))
            throw new InvalidDataException("Review the wheel and TrueAxis in HidHide Configuration Client.");
        return lines;
    }

    void Undo()
    {
        var lines = ReadUndo();
        var devices = List(Devices);
        if (Contains(devices, lines[0])) Write(Devices, devices, lines[0], remove: true);
        if (lines[2] == "1" && devices.Count == 0 && Flag(Active)) SetActive(false);
        if (lines[1] != "")
        {
            var apps = List(Apps);
            if (Contains(apps, lines[1]))
            {
                if (Flag(Inverse)) throw new InvalidOperationException("Wheel restored. Remove TrueAxis from the inverse list in HidHide, then retry undo.");
                Write(Apps, apps, lines[1], remove: true);
            }
        }
        File.Delete(journal);
    }

    bool Flag(uint code) => control(code, null)[0] != 0;

    void SetActive(bool active)
    {
        control(Active + 4, new byte[] { active ? (byte)1 : (byte)0 });
        if (Flag(Active) != active) throw new IOException();
    }

    List<string> List(uint code) => Encoding.Unicode.GetString(control(code, null))
        .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).ToList();

    static bool Contains(List<string> list, string value) => list.Contains(value, StringComparer.OrdinalIgnoreCase);

    void Write(uint code, List<string> list, string value, bool remove = false)
    {
        if (remove) list.RemoveAll(s => string.Equals(s, value, StringComparison.OrdinalIgnoreCase));
        else list.Add(value);
        control(code + 4, Encoding.Unicode.GetBytes(string.Join("\0", list) + "\0\0"));
        if (!List(code).SequenceEqual(list, StringComparer.OrdinalIgnoreCase)) throw new IOException();
    }

    static string WheelPath(Joy? joy)
    {
        if (joy == null || joy.Virtual || !InputHub.Instance.Ready) return "";
        return InputHub.Instance.Invoke(() =>
        {
            if (!joy.Attached || joy.Handle == IntPtr.Zero) return "";
            int type = SDL_JoystickGetType(joy.Handle);
            if (type != 2 && (type != 0 || joy.Name.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) < 0)) return "";
            return Marshal.PtrToStringAnsi(SDL_JoystickPath(joy.Handle)) ?? "";
        });
    }

    static string? UsbInstance(string path)
    {
        var parts = path.ToUpperInvariant().Split('#');
        if (parts.Length != 4 || parts[0] != @"\\?\HID" || !parts[1].StartsWith("VID_")) return null;
        var id = @"HID\" + parts[1] + "\\" + parts[2];
        if (CM_Locate_DevNode(out uint node, id, 0) != 0) return null;
        var parent = new StringBuilder(200);
        while (CM_Get_Parent(out node, node, 0) == 0 && CM_Get_Device_ID(node, parent, parent.Capacity, 0) == 0)
        {
            if (parent.ToString().StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase)) return id;
        }
        return null;
    }

    static SafeFileHandle Open(string path, uint access) => CreateFile(path, access, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr SDL_JoystickPath(IntPtr joystick);
    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int SDL_JoystickGetType(IntPtr joystick);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNode(out uint node, string id, int flags);
    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_Parent(out uint parent, uint node, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID(uint node, StringBuilder id, int size, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, int share, IntPtr security, int mode, int flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle driver, uint code, byte[]? input, int length, [Out] byte[]? output, int size, out int count, IntPtr overlapped);
}
