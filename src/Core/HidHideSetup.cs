using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;
using TrueAxis.Engine;

namespace TrueAxis.Core;

internal static class HidHideSetup
{
    const string Url = "https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe";
    const string Hash = "F4BBBCB82E6258641B887C74BC81C4C5F66E4AA811808DFC304347687B7605F6";

    internal static bool Installed
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HidHide");
            return key != null;
        }
    }

    internal static string Run()
    {
        try
        {
            if (!Installed)
            {
                var code = InstallDriver();
                if (code == 1602 || code == 1223) return "HidHide setup was cancelled. TrueAxis works without wheel hiding.";
                if (code != 0 && code != 3010)
                    throw new Win32Exception(code);
                if (!Installed && code == 0) throw new InvalidOperationException("Driver registration missing.");
                HidHide.SetAutomatic(true);
                return "Restart Windows before using automatic wheel hiding. TrueAxis is ready to use.";
            }
            HidHide.SetAutomatic(true);
            return "Automatic wheel hiding is on. You can turn it off in Setup.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "HidHide setup was cancelled. TrueAxis works without wheel hiding.";
        }
        catch (Exception ex)
        {
            Log.Write("[HIDHIDE] " + ex.Message);
            return "Wheel hiding could not be enabled. Use TrueAxis now or rerun setup to retry.";
        }
    }

    static int InstallDriver()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var path = Path.Combine(dir.FullName, "HidHide.exe");
        try
        {
            var request = WebRequest.CreateHttp(Url);
            request.Timeout = request.ReadWriteTimeout = 15000;
            using (var response = request.GetResponse())
            using (var source = response.GetResponseStream())
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (response.ContentLength != 8078016) throw new InvalidDataException("Unexpected installer size.");
                source.CopyTo(output);
            }
            using var file = File.OpenRead(path);
            Verify(file);
            using var process = Process.Start(new ProcessStartInfo(path, "/exenoui /qn /norestart")
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = dir.FullName
            });
            process.WaitForExit();
            return process.ExitCode;
        }
        finally
        {
            try { File.Delete(path); dir.Delete(); }
            catch (Exception ex) { Log.Write("[HIDHIDE] " + ex.Message); }
        }
    }

    static unsafe void Verify(FileStream file)
    {
        using var sha = SHA256.Create();
        if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != Hash)
            throw new InvalidDataException("HidHide installer hash mismatch.");
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* path = file.Name)
        {
            var info = new TrustFile { Size = sizeof(TrustFile), Path = path, Handle = file.SafeFileHandle.DangerousGetHandle() };
            var data = new TrustData { Size = sizeof(TrustData), Ui = 2, Choice = 1, File = &info, Flags = 0x80 };
            if (WinVerifyTrust(new IntPtr(-1), ref action, &data) != 0)
                throw new InvalidDataException("Untrusted HidHide installer.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct TrustFile
    {
        public int Size;
        public char* Path;
        public IntPtr Handle, Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct TrustData
    {
        public int Size;
        public IntPtr Policy, Client;
        public int Ui, Revocation, Choice;
        public TrustFile* File;
        public int State;
        public IntPtr StateData, Url;
        public int Flags, Context;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern unsafe int WinVerifyTrust(IntPtr window, ref Guid action, TrustData* data);
}
