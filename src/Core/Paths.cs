using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TrueAxis.Core;

/// <summary>Where TrueAxis keeps its files. The data folder and file names are the ones 4.x used, so settings carry over.</summary>
public static class Paths
{
#if COMP
    public const string AppName = "TrueAxis Comp";
#else
    public const string AppName = "TrueAxis";
#endif

    public static string Data { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);

    public static string Local { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public static string Settings => Path.Combine(Data, "trueaxis_settings.json");
    public static string Buttons => Path.Combine(Data, "trueaxis_buttons.json");
    public static string Macros => Path.Combine(Data, "trueaxis_macros.json");
    public static string UpdateState => Path.Combine(Data, "update_state.json");
    public static string InstallId => Path.Combine(Data, "install_id.json");
    public static string TelemetryState => Path.Combine(Data, "telemetry_state.json");
    public static string Log => Path.Combine(Data, "trueaxis.log");

    public static string Self => Process.GetCurrentProcess().MainModule?.FileName ?? Assembly.GetExecutingAssembly().Location;
    public static string SelfDir => Path.GetDirectoryName(Self) ?? AppDomain.CurrentDomain.BaseDirectory;

    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>Copy settings from the places 4.x looked before it settled on %AppData%\TrueAxis.</summary>
    public static void MigrateLegacy()
    {
        try { Directory.CreateDirectory(Data); } catch { }
#if !COMP
        Migrate(Settings, Path.Combine(SelfDir, "trueaxis_settings.json"));
        Migrate(Buttons, Path.Combine(SelfDir, "trueaxis_buttons.json"));
        Migrate(Macros,
            Path.Combine(SelfDir, "trueaxis_macros.json"),
            Path.Combine(Documents, "trueaxis_macros.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "trueaxis_macros.json"));
#endif
    }

    static void Migrate(string target, params string[] legacy)
    {
        if (File.Exists(target)) return;
        foreach (var old in legacy)
        {
            try
            {
                if (string.Equals(Path.GetFullPath(old), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(old)) continue;
                File.Copy(old, target);
                return;
            }
            catch { }
        }
    }

    // ---- bundled native libraries ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetDllDirectoryW(string? path);

    /// <summary>
    /// Unpack a bundled native DLL to %LocalAppData%\TrueAxis\runtime\&lt;folder&gt; (once per version) and return its path.
    /// The exe stays a single file; the copy is reused on every later start.
    /// </summary>
    public static string Unpack(string folder, string name)
    {
        var dir = Path.Combine(Local, "runtime", folder);
        var path = Path.Combine(dir, name);
        using var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("native/" + name)
            ?? throw new FileNotFoundException("Bundled library missing: " + name);
        if (File.Exists(path) && new FileInfo(path).Length == src.Length) return path;
        Directory.CreateDirectory(dir);
        var tmp = path + "." + Process.GetCurrentProcess().Id + ".tmp";
        using (var dst = File.Create(tmp)) src.CopyTo(dst);
        try
        {
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        catch
        {
            // Another TrueAxis process holds the loaded copy; it has the same bytes
            try { File.Delete(tmp); } catch { }
        }
        return path;
    }

    /// <summary>Load a native library by full path, so later [DllImport]s by name bind to this copy.</summary>
    public static bool Load(string path) => LoadLibraryW(path) != IntPtr.Zero;
}
