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
    internal record Option(string Text, string Action = "", string Device = "");

    // Shared/HidHideIoctlContract.h: device 0x8001, FILE_READ_DATA, functions 2048 through 2054.
    const uint Apps = 0x80016000, Devices = Apps + 8, Active = Apps + 16, Inverse = Apps + 24;
    readonly Func<uint, byte[]?, byte[]> control;
    readonly string journal;

    internal HidHide(Func<uint, byte[]?, byte[]> control, string journal)
    {
        this.control = control;
        this.journal = journal;
    }

    internal static Option Check(Joy? selected, Option? apply)
    {
        using var driver = Open(@"\\.\HidHide", 0x80000000);
        if (driver.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 2 || error == 3)
                return new("Install HidHide from its official releases, then restart Windows.", "Get HidHide");
            throw new InvalidOperationException("Close HidHide Configuration Client and try again.");
        }

        var hide = new HidHide((code, data) => Control(driver, code, data), Journal);
        if (File.Exists(hide.journal))
        {
            if (apply?.Action != "Undo hiding")
                return new("TrueAxis saved a HidHide change for " + hide.ReadUndo()[0] + ". You can undo it even while disconnected.", "Undo hiding");
            hide.Undo();
            return new("HidHide changes undone. Restart affected games.");
        }

        var path = WheelPath(selected);
        var id = UsbInstance(path);
        if (id == null) return new("Select a connected USB wheel with a Windows HID path.");
        if (apply != null && apply.Device != id) return new("The selected wheel changed. Check again.");
        var image = new StringBuilder(32768);
        int size = image.Capacity;
        if (!QueryFullProcessImageName(new IntPtr(-1), 1, image, ref size)) throw new Win32Exception();
        if (apply?.Action == "Hide wheel" && !hide.Flag(Active))
            return new("HidHide was turned off. Reopen this panel to review the change.");
        return hide.Configure(id, image.ToString(), apply != null, () =>
        {
            using var wheel = Open(path, 0x80000000);
            if (wheel.IsInvalid) throw new InvalidOperationException("TrueAxis could not reopen the wheel.");
        });
    }

    internal static string Journal => Path.Combine(Paths.Local, "hidhide.undo");

    internal static bool RestoreForUninstall()
    {
        if (!File.Exists(Journal)) return true;
        using var driver = Open(@"\\.\HidHide", 0x80000000);
        if (driver.IsInvalid) return false;
        try
        {
            new HidHide((code, data) => Control(driver, code, data), Journal).Undo();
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

    internal Option Configure(string id, string image, bool apply, Action verify)
    {
        if (Flag(Inverse)) return new("HidHide uses inverse mode. Manage this wheel in HidHide Configuration Client.");
        var devices = List(Devices);
        if (Contains(devices, id)) return new("This wheel is already listed in HidHide. Manage it there.");
        bool enable = !Flag(Active);
        if (enable && devices.Count > 0)
            return new("Enabling HidHide would hide other devices. Review them in HidHide Configuration Client.");
        var apps = List(Apps);
        bool add = !Contains(apps, image);
        if (!apply) return new("HidHide will hide this wheel system-wide, even after TrueAxis exits. Allowed apps, including TrueAxis, can still read it. Games can use the virtual controller. Undo here before uninstalling.",
            enable ? "Enable and hide" : "Hide wheel", id);

        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        using (var file = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            using var writer = new StreamWriter(file);
            writer.WriteLine(id);
            writer.WriteLine(add ? image : "");
            writer.WriteLine(enable ? "1" : "0");
            writer.Flush();
            file.Flush(true);
        }
        try
        {
            if (add) Write(Apps, apps, image);
            Write(Devices, devices, id);
            if (enable) SetActive(true);
            verify();
            return new("Wheel hidden system-wide. Restart affected games. Undo here before uninstalling.", "Undo hiding");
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
            if (!joy.Attached || joy.Handle == IntPtr.Zero ||
                (SDL_JoystickGetType(joy.Handle) != 2 && joy.Name.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) < 0))
                return "";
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
