using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;
using TrueAxis.Engine;

namespace TrueAxis.Core;

/// <summary>
/// The Windows install, Taelo style: TrueAxis.exe in %LocalAppData%\Programs\TrueAxis, a Start menu shortcut and an
/// entry in Settings, Apps. Everything is per user, so no admin rights are needed. TrueAxisSetup.exe is the same file
/// as TrueAxis.exe; its name (or --install) opens the setup window, and the Inno-style silent flags the 4.x updater
/// passes (/VERYSILENT /INSTALLDIR= /LOG= /NOSTART) install without a window.
/// </summary>
public static class Install
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TrueAxis";

    public static string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TrueAxis");
    public static string Exe => Path.Combine(Dir, "TrueAxis.exe");

    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TrueAxis.lnk");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TrueAxis.lnk");

    static string Self => Paths.Self;

    public static bool IsSetup(string[] args) =>
        args.Contains("--install") || Path.GetFileNameWithoutExtension(Self).StartsWith("TrueAxisSetup", StringComparison.OrdinalIgnoreCase);

    public static bool IsUninstall(string[] args) => args.Contains("--uninstall");

    /// <summary>
    /// Silent install. 4.x's updater starts the setup with /INSTALLDIR=, /LOG= and /NOSTART plus the manifest's
    /// installer_args, so /INSTALLDIR= alone also means silent.
    /// </summary>
    public static bool IsSilent(string[] args) => args.Any(a => a.ToUpperInvariant() is "/VERYSILENT" or "/SILENT" or "/QUIET"
        || a.StartsWith("/INSTALLDIR=", StringComparison.OrdinalIgnoreCase));

    static string? Arg(string[] args, string prefix)
    {
        var a = args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return a?.Substring(prefix.Length).Trim('"');
    }

    static bool Flag(string[] args, string name) => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The version already installed, if any.</summary>
    public static Version? Installed
    {
        get
        {
            if (!File.Exists(Exe)) return null;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(Exe);
                return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
            }
            catch
            {
                return new Version(0, 0, 0);
            }
        }
    }

    public static bool HasDesktopShortcut => File.Exists(DesktopLink);

    // ---- install ----

    /// <summary>Copy this exe into place and register it. Reports copy progress from 0 to 1.</summary>
    public static string Run(string dir, bool desktopShortcut, bool keepDesktop, Action<double>? progress, Action<string>? log = null)
    {
        log ??= _ => { };
        dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "TrueAxis.exe");
        var samePlace = string.Equals(Path.GetFullPath(Self), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);

        CloseRunning(dir, log);
        MoveLegacy(dir, log);

        if (!samePlace)
        {
            var incoming = target + ".new";
            var old = target + ".old";
            try
            {
                Copy(Self, incoming, progress);
            }
            catch
            {
                // A failed copy (a full disk, say) leaves nothing behind
                try { File.Delete(incoming); }
                catch { }
                throw;
            }
            Retry(() =>
            {
                // A running exe can be renamed but not overwritten; the old file goes on the next start
                if (File.Exists(target))
                {
                    try { File.Delete(old); }
                    catch { }
                    File.Move(target, old);
                }
                File.Move(incoming, target);
            });
            log("Installed " + target);
        }
        progress?.Invoke(1);

        if (string.Equals(dir, Dir, StringComparison.OrdinalIgnoreCase))
        {
            Shortcut(StartMenuLink, target);
            if (desktopShortcut) Shortcut(DesktopLink, target);
            else if (!keepDesktop) TryDelete(DesktopLink);
            Register(target);
        }
        WriteReceipt(dir, target);
        return target;
    }

    /// <summary>
    /// The silent install the updaters run: 4.x with /VERYSILENT /INSTALLDIR= /LOG= /NOSTART, then checks the receipt;
    /// 5.x with /UPDATE /WAITPID=, then this writes update_state.json and starts the new version.
    /// </summary>
    public static int RunSilent(string[] args)
    {
        var logPath = Arg(args, "/LOG=");
        void Write(string line)
        {
            if (string.IsNullOrEmpty(logPath)) return;
            try { File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); }
            catch { }
        }
        var update = Flag(args, "/UPDATE");
        var dir = Arg(args, "/INSTALLDIR=");
        if (string.IsNullOrWhiteSpace(dir)) dir = Dir;
        Write($"TrueAxis setup {Backend.CurrentVersion} into {dir}");
        try
        {
            if (int.TryParse(Arg(args, "/WAITPID="), out var pid))
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    p.WaitForExit(30000);
                }
                catch { /* already gone */ }
            }
            var target = Run(dir!, desktopShortcut: false, keepDesktop: true, null, Write);
            if (update) WriteUpdateState("success", "", Path.GetDirectoryName(target)!, target);
            if (!Flag(args, "/NOSTART")) Launch(target);
            Write("Done");
            return 0;
        }
        catch (Exception e)
        {
            Write("Failed: " + e);
            if (update)
            {
                WriteUpdateState("failed", "Update failed: " + e.Message, dir!, Path.Combine(dir!, "TrueAxis.exe"));
                var old = Path.Combine(dir!, "TrueAxis.exe");
                if (File.Exists(old) && !Flag(args, "/NOSTART")) Launch(old);
            }
            return 1;
        }
    }

    static void Copy(string from, string to, Action<double>? progress)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        var buf = new byte[1 << 20];
        long got = 0;
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            dst.Write(buf, 0, n);
            got += n;
            progress?.Invoke((double)got / src.Length);
        }
    }

    static void Retry(Action a)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                a();
                return;
            }
            catch when (i < 30)
            {
                Thread.Sleep(500);
            }
        }
    }

    /// <summary>Close every TrueAxis started from the install folder (4.x or 5.x), except this process.</summary>
    static void CloseRunning(string dir, Action<string> log)
    {
        var me = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcessesByName("TrueAxis"))
        {
            try
            {
                if (p.Id == me) continue;
                string? path = null;
                try { path = p.MainModule?.FileName; }
                catch { }
                if (path != null && !path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                log($"Closing TrueAxis (pid {p.Id})");
                if (!p.CloseMainWindow() || !p.WaitForExit(4000))
                {
                    p.Kill();
                    p.WaitForExit(4000);
                }
            }
            catch (Exception e)
            {
                log("Could not close a running TrueAxis: " + e.Message);
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    /// <summary>The 4.x Python build kept a _internal folder next to the exe. Keep it aside for a manual rollback.</summary>
    static void MoveLegacy(string dir, Action<string> log)
    {
        var internalDir = Path.Combine(dir, "_internal");
        if (!Directory.Exists(internalDir)) return;
        try
        {
            var dest = Path.Combine(Paths.Local, "Legacy", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(dest);
            Directory.Move(internalDir, Path.Combine(dest, "_internal"));
            var exe = Path.Combine(dir, "TrueAxis.exe");
            if (File.Exists(exe)) File.Copy(exe, Path.Combine(dest, "TrueAxis.exe"), true);
            foreach (var name in new[] { "licenses" })
            {
                var d = Path.Combine(dir, name);
                if (Directory.Exists(d)) Directory.Move(d, Path.Combine(dest, name));
            }
            log("Kept the 4.x files in " + dest);
        }
        catch (Exception e)
        {
            // Harmless to leave in place
            log("Could not move the 4.x files: " + e.Message);
        }
    }

    static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var f = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>The receipt the 4.x updater checks after a silent install.</summary>
    static void WriteReceipt(string dir, string target)
    {
        var receipt = new JObjBuilder()
            .Add("app", "trueaxis")
            .Add("version", Backend.CurrentVersion)
            .Add("install_dir", dir)
            .Add("target", target)
            .Add("exe_sha256", Sha256(target))
            .Add("updated_at", DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            .Build();
        foreach (var path in new[] { Path.Combine(dir, ".trueaxis-install.json"), Path.Combine(Paths.Local, "install.json") })
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Json.Write(receipt));
            }
            catch { }
        }
    }

    static void WriteUpdateState(string status, string message, string dir, string target)
    {
        try
        {
            Json.SaveAtomic(Paths.UpdateState, new JObjBuilder()
                .Add("status", status)
                .Add("version", Backend.CurrentVersion)
                .Add("message", message)
                .Add("install_dir", dir)
                .Add("target", target)
                .Add("installer", "trueaxis_installer")
                .Add("updated_at", DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                .Build());
        }
        catch { }
    }

    /// <summary>Keep the Apps entry in step after an update swapped the exe. Runs silently on every start.</summary>
    public static void Refresh()
    {
        try
        {
            TryDelete(Exe + ".old");
            if (!string.Equals(Path.GetFullPath(Self), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase)) return;
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            if (key != null && (key.GetValue("DisplayVersion") as string) == Backend.CurrentVersion) return;
            Register(Exe);
            if (!File.Exists(StartMenuLink)) Shortcut(StartMenuLink, Exe);
        }
        catch { }
    }

    static void Register(string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "TrueAxis");
        key.SetValue("DisplayVersion", Backend.CurrentVersion);
        key.SetValue("Publisher", "nieqtv");
        key.SetValue("DisplayIcon", exe + ",0");
        key.SetValue("InstallLocation", Path.GetDirectoryName(exe)!);
        key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
        key.SetValue("URLInfoAbout", "https://trueaxis.nl");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    }

    // ---- uninstall ----

    static string? _cleanup;

    /// <summary>
    /// Remove the shortcuts, autostart and the Apps entry. The install folder goes once this process has exited
    /// (see <see cref="FinishUninstall"/>). Settings in %AppData%\TrueAxis stay unless <paramref name="removeData"/> is set.
    /// </summary>
    public static void Uninstall(bool removeData)
    {
        if (!HidHide.RestoreForUninstall())
            throw new InvalidOperationException("Wheel may still be hidden. Removal stopped and recovery data kept. Check HidHide, then retry or undo in Setup.");

        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        AutoStart.Disable();
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); }
        catch { }
        _cleanup = $"rmdir /s /q \"{Dir}\"";
        if (removeData) _cleanup += $" & rmdir /s /q \"{Paths.Data}\" & if not exist \"{HidHide.Journal}\" if not exist \"{HidHide.Session}\" rmdir /s /q \"{Paths.Local}\"";
    }

    /// <summary>The running exe cannot delete itself; a hidden shell waits a moment for it to exit, then removes the folders.</summary>
    public static void FinishUninstall()
    {
        if (_cleanup == null) return;
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & " + _cleanup)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        });
        _cleanup = null;
    }

    public static void Launch(string? exe = null)
    {
        exe ??= Exe;
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
    }

    static void Shortcut(string path, string target)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic link = shell.CreateShortcut(path);
                link.TargetPath = target;
                link.WorkingDirectory = Path.GetDirectoryName(target);
                link.IconLocation = target + ",0";
                link.Description = "TrueAxis";
                link.Save();
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
        catch { }
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    /// <summary>Ordered JSON objects without pulling the backend's JObj helpers into the setup path.</summary>
    sealed class JObjBuilder
    {
        readonly JObj _o = new();
        public JObjBuilder Add(string key, object value)
        {
            _o[key] = value;
            return this;
        }
        public JObj Build() => _o;
    }
}
