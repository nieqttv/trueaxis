using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TrueAxis.Engine;

/// <summary>One HID top-level collection, with the fields hidapi's enumerate() reported in 4.x.</summary>
public sealed class HidInfo
{
    public string Path = "";
    public int VendorId;
    public int ProductId;
    public int Release;
    public int UsagePage;
    public int Usage;
    public int Interface = -1;
    public string Manufacturer = "";
    public string Product = "";
    public string Serial = "";
    // Filled in by the wheel code
    public string Name = "";
    public string Protocol = "";
    public string SupportKind = "";
    public string MatchReason = "";
}

/// <summary>Windows HID access with hidapi semantics: reports start with the report id and are padded to the device's length.</summary>
public sealed class HidDevice : IDisposable
{
    readonly SafeFileHandle _h;
    readonly int _outLen, _inLen, _featLen;

    HidDevice(SafeFileHandle h, int outLen, int inLen, int featLen)
    {
        _h = h;
        _outLen = outLen;
        _inLen = inLen;
        _featLen = featLen;
    }

    public static HidDevice Open(string path)
    {
        var h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
            IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        Hid.Caps(h, out var caps);
        return new HidDevice(h, caps.OutputReportByteLength, caps.InputReportByteLength, caps.FeatureReportByteLength);
    }

    /// <summary>hid_write: returns the number of bytes accepted, or -1.</summary>
    public int Write(byte[] report)
    {
        var len = Math.Max(report.Length, _outLen);
        var buf = new byte[len];
        Array.Copy(report, buf, report.Length);
        using var ev = new ManualResetEvent(false);
        var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
        unsafe
        {
            fixed (byte* p = buf)
            {
                if (!Native.WriteFile(_h, p, len, out _, ref ov))
                {
                    if (Marshal.GetLastWin32Error() != Native.ERROR_IO_PENDING) return -1;
                    if (!ev.WaitOne(1000))
                    {
                        Native.CancelIo(_h);
                        return -1;
                    }
                }
                if (!Native.GetOverlappedResult(_h, ref ov, out var written, false)) return -1;
                return written > 0 ? report.Length : -1;
            }
        }
    }

    /// <summary>hid_read_timeout: the input report (a leading report id of 0 is dropped), or empty on timeout.</summary>
    public byte[] Read(int timeoutMs)
    {
        if (_inLen <= 0) return Array.Empty<byte>();
        var buf = new byte[_inLen];
        using var ev = new ManualResetEvent(false);
        var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
        unsafe
        {
            fixed (byte* p = buf)
            {
                if (!Native.ReadFile(_h, p, buf.Length, out _, ref ov))
                {
                    if (Marshal.GetLastWin32Error() != Native.ERROR_IO_PENDING) return Array.Empty<byte>();
                    if (!ev.WaitOne(timeoutMs))
                    {
                        Native.CancelIo(_h);
                        Native.GetOverlappedResult(_h, ref ov, out _, true);
                        return Array.Empty<byte>();
                    }
                }
                if (!Native.GetOverlappedResult(_h, ref ov, out var read, false) || read <= 0) return Array.Empty<byte>();
                if (buf[0] == 0)
                {
                    var r = new byte[read - 1];
                    Array.Copy(buf, 1, r, 0, read - 1);
                    return r;
                }
                var full = new byte[read];
                Array.Copy(buf, full, read);
                return full;
            }
        }
    }

    /// <summary>hid_send_feature_report: bytes sent, or -1.</summary>
    public int SendFeature(byte[] report)
    {
        var buf = new byte[Math.Max(report.Length, _featLen)];
        Array.Copy(report, buf, report.Length);
        return Native.HidD_SetFeature(_h, buf, buf.Length) ? report.Length : -1;
    }

    public void Dispose() => _h.Dispose();

    static class Native
    {
        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        public const int ERROR_IO_PENDING = 997;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern unsafe bool WriteFile(SafeFileHandle h, byte* buf, int len, out int written, ref NativeOverlapped ov);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern unsafe bool ReadFile(SafeFileHandle h, byte* buf, int len, out int read, ref NativeOverlapped ov);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(SafeFileHandle h, ref NativeOverlapped ov, out int transferred, bool wait);

        [DllImport("kernel32.dll")]
        public static extern bool CancelIo(SafeFileHandle h);

        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
    }
}

public static class Hid
{
    static readonly Regex InterfaceInPath = new(@"&mi_([0-9a-f]{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Every HID collection, like hidapi.enumerate(); optionally only one vendor.</summary>
    public static List<HidInfo> Enumerate(int vendorId = 0)
    {
        var list = new List<HidInfo>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return list;
        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface); i++)
            {
                var path = InterfacePath(set, ref iface);
                if (path == null) continue;
                var info = Describe(path, vendorId);
                if (info != null) list.Add(info);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    static HidInfo? Describe(string path, int vendorId)
    {
        // Zero access is enough for attributes and strings, even for keyboards and mice Windows keeps to itself
        using var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(h, ref attr)) return null;
        if (vendorId != 0 && attr.VendorID != vendorId) return null;
        var info = new HidInfo
        {
            Path = path,
            VendorId = attr.VendorID,
            ProductId = attr.ProductID,
            Release = attr.VersionNumber,
            Manufacturer = Str(h, HidD_GetManufacturerString),
            Product = Str(h, HidD_GetProductString),
            Serial = Str(h, HidD_GetSerialNumberString),
        };
        if (Caps(h, out var caps))
        {
            info.UsagePage = caps.UsagePage;
            info.Usage = caps.Usage;
        }
        var m = InterfaceInPath.Match(path);
        if (m.Success) info.Interface = Convert.ToInt32(m.Groups[1].Value, 16);
        return info;
    }

    internal static bool Caps(SafeFileHandle h, out HIDP_CAPS caps)
    {
        caps = default;
        if (!HidD_GetPreparsedData(h, out var pp)) return false;
        try
        {
            return HidP_GetCaps(pp, out caps) == 0x00110000; // HIDP_STATUS_SUCCESS
        }
        finally
        {
            HidD_FreePreparsedData(pp);
        }
    }

    delegate bool StringGetter(SafeFileHandle h, byte[] buf, int len);

    static string Str(SafeFileHandle h, StringGetter get)
    {
        var buf = new byte[512];
        if (!get(h, buf, buf.Length)) return "";
        var s = Encoding.Unicode.GetString(buf);
        var nul = s.IndexOf('\0');
        return nul >= 0 ? s.Substring(0, nul) : s;
    }

    static string? InterfacePath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA iface)
    {
        SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var size, IntPtr.Zero);
        if (size <= 0) return null;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
            if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, buf, size, out _, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(buf + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES attr);
    [DllImport("hid.dll")] static extern bool HidD_GetManufacturerString(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetSerialNumberString(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr parent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);

    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
}
