using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TrueAxis.Core;

namespace TrueAxis.Engine;

public sealed partial class Backend
{
#if COMP
    public const string Channel = "comp";
#else
    public const string Channel = "competitive";
#endif
    public const string Platform = "windows-x64";
    static readonly string[] SiteBases = { "https://trueaxis.nl", "https://trueaccess.nl" };
#if !COMP
    static readonly HashSet<string> TrustedHosts = new(StringComparer.OrdinalIgnoreCase) { "trueaxis.nl", "www.trueaxis.nl", "trueaccess.nl", "www.trueaccess.nl" };
    /// <summary>
    /// TRUEAXIS_UPDATE_URL points the update check at a local test server (loopback only, http allowed there),
    /// so the full update path can be tried without publishing. Unset, nothing changes.
    /// </summary>
    static readonly Uri? TestUpdateUrl =
        Uri.TryCreate(Environment.GetEnvironmentVariable("TRUEAXIS_UPDATE_URL") ?? "", UriKind.Absolute, out var t) && t.IsLoopback ? t : null;
    static string VersionUrl => TestUpdateUrl?.AbsoluteUri ?? "https://trueaxis.nl/version.json";
    const string DownloadPage = "https://trueaxis.nl/versions-competitive.html";
#endif
    const string VigemUrl = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe";
    static string UserAgent => $"TrueAxis/{CurrentVersion} ({Channel})";

    string _installId = "";
#if !COMP
    JObj? _manifest;
    int _checking;
    bool _updateAvailable;
    string _latestVersion = "";
    double _updateProgress;
    bool _updateBusy;
#endif
    string _vigemStatus = "";

#if !COMP
    public bool UpdateAvailable => _updateAvailable;
    public string LatestVersion => _latestVersion;
    /// <summary>0..1 while an update downloads; drives the footer progress line.</summary>
    public double UpdateProgress => _updateProgress;
    public bool UpdateBusy => _updateBusy;
#endif
    public string VigemStatus => _vigemStatus;

    static Backend()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
    }

#if !COMP
    // ---- versions ----

    static (int[] Numbers, int Weight, int Suffix) VersionKey(string? version)
    {
        var text = (version ?? "").Trim().ToLowerInvariant().TrimStart('v');
        var numbers = Regex.Matches(text, @"\d+").Cast<Match>().Take(4).Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToList();
        while (numbers.Count < 4) numbers.Add(0);
        var weight = text.Contains("alpha") ? -3 : text.Contains("beta") ? -2 : text.Contains("rc") ? -1 : 0;
        var m2 = Regex.Match(text, @"(?:alpha|beta|rc)[.-]?(\d+)");
        return (numbers.ToArray(), weight, m2.Success && int.TryParse(m2.Groups[1].Value, out var s) ? s : 0);
    }

    public static int CompareVersions(string a, string b)
    {
        var x = VersionKey(a);
        var y = VersionKey(b);
        for (var i = 0; i < 4; i++)
            if (x.Numbers[i] != y.Numbers[i]) return x.Numbers[i] > y.Numbers[i] ? 1 : -1;
        if (x.Weight != y.Weight) return x.Weight > y.Weight ? 1 : -1;
        if (x.Suffix != y.Suffix) return x.Suffix > y.Suffix ? 1 : -1;
        return 0;
    }

    // ---- http ----

    static string Get(string url, int timeoutMs)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = UserAgent;
        req.Timeout = req.ReadWriteTimeout = timeoutMs;
        req.Headers["Cache-Control"] = "no-cache";
        req.Headers["Pragma"] = "no-cache";
        using var resp = (HttpWebResponse)req.GetResponse();
        using var r = new StreamReader(resp.GetResponseStream()!, Encoding.UTF8);
        return r.ReadToEnd();
    }

#endif
    static (bool Ok, string Error) Post(IEnumerable<string> urls, JObj payload, int timeoutMs)
    {
        var body = Encoding.UTF8.GetBytes(Json.Write(payload, indent: false));
        var last = "No endpoint configured";
        foreach (var url in urls)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Accept = "application/json";
                req.UserAgent = UserAgent;
                req.Timeout = req.ReadWriteTimeout = timeoutMs;
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using var resp = (HttpWebResponse)req.GetResponse();
                var code = (int)resp.StatusCode;
                if (code is >= 200 and < 300) return (true, "");
                last = $"HTTP {code} from {url}";
            }
            catch (WebException e) when (e.Response is HttpWebResponse r)
            {
                last = $"HTTP {(int)r.StatusCode} from {url}";
            }
            catch (Exception e)
            {
                last = $"{e.GetType().Name}: {e.Message}";
            }
        }
        return (false, last);
    }

#if !COMP
    // ---- update check ----

    static JObj NormalizeManifest(object? data)
    {
        if (data is not JObj d) throw new FormatException("Update manifest is not valid JSON");
        var version = (Convert.ToString(d["version"], System.Globalization.CultureInfo.InvariantCulture) ?? "").Trim().TrimStart('v');
        if (version.Length == 0) throw new FormatException("Update manifest is missing version");
        var channel = (d["channel"] as string ?? d["edition"] as string ?? Channel).Trim().ToLowerInvariant();
        if (channel is "comp") channel = "competitive";
        var platform = (d["platform"] as string ?? Platform).Trim().ToLowerInvariant();
        if (platform is not ("windows" or "windows-x64" or "win64")) throw new FormatException("Unsupported update platform: " + platform);
        var raw = (d["download_url"] as string ?? d["url"] as string ?? "").Trim();
        if (raw.Length == 0) throw new FormatException("Update manifest is missing download_url");
        var url = new Uri(new Uri(VersionUrl), raw);
        var test = TestUpdateUrl != null && url.IsLoopback;
        if (!test && (url.Scheme != "https" || !TrustedHosts.Contains(url.Host))) throw new FormatException("Update download URL is not trusted");
        string Str(params string[] keys) => keys.Select(k => d[k] is { } v ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null).FirstOrDefault(v => !string.IsNullOrEmpty(v))?.Trim() ?? "";
        var rawSize = d["size"] ?? d["size_bytes"];
        long? size = rawSize == null ? null : (long)Json.ToDouble(rawSize, -1);
        if (size < 0) size = null;
        return new JObj
        {
            ["app"] = Str("app").ToLowerInvariant() is { Length: > 0 } app ? app : "trueaxis",
            ["channel"] = channel,
            ["version"] = version,
            ["min_supported_version"] = Str("min_supported_version", "minimum_version") is { Length: > 0 } min ? min : "0",
            ["auto_update_min_version"] = Str("auto_update_min_version", "min_supported_version", "minimum_version") is { Length: > 0 } am ? am : "0",
            ["update_blocked"] = d.Bool("update_blocked"),
            ["update_block_reason"] = Str("update_block_reason"),
            ["download_url"] = url.AbsoluteUri,
            ["sha256"] = Str("sha256").ToLowerInvariant(),
            ["size"] = size,
            ["installer_type"] = Str("installer_type").ToLowerInvariant() is { Length: > 0 } t ? t : "inno",
        };
    }

    /// <summary>Ask the site for the latest version; with install, go straight on to installing it when newer.</summary>
    public void CheckForUpdates(bool quiet, bool install = false)
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                var m = NormalizeManifest(Json.Parse(Get($"{VersionUrl}?_={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", 10000)));
                if (m.Str("app") != "trueaxis") throw new FormatException("Update manifest is for a different app");
                if (m.Str("channel") != Channel) throw new FormatException("Update manifest is for a different channel");
                var latest = m.Str("version");
                var available = !m.Bool("update_blocked") && CompareVersions(latest, CurrentVersion) > 0;
                Ui(() =>
                {
                    var was = _updateAvailable;
                    _manifest = m;
                    _latestVersion = latest;
                    _updateAvailable = available;
                    Notify(nameof(UpdateAvailable), nameof(LatestVersion));
                    if (available && install)
                    {
                        InstallUpdate();
                        return;
                    }
                    if (available)
                    {
                        if (!was) SendTelemetry("update_available", new JObj { ["latest_version"] = latest });
                        if (!was || !quiet) Status($"Update available: v{latest}", Tone.Success);
                    }
                    else if (!quiet) Status("Up to date", Tone.Success);
                });
            }
            catch (Exception e)
            {
                Log.Write("Update check failed: " + e.Message);
                if (!quiet) Status("Couldn't check for updates", Tone.Error);
            }
            finally
            {
                Interlocked.Exchange(ref _checking, 0);
            }
        });
    }

    void ConsumeUpdateState()
    {
        try
        {
            if (Json.LoadWithBackup(Paths.UpdateState) is not JObj s) return;
            var status = s.Str("status").ToLowerInvariant();
            var version = (Convert.ToString(s["version"] ?? CurrentVersion, System.Globalization.CultureInfo.InvariantCulture) ?? "").TrimStart('v');
            var message = s.Str("message");
            var dir = s.Str("install_dir").Trim();
            if (status == "success" && CompareVersions(CurrentVersion, version) < 0)
            {
                status = "failed";
                message = $"Update did not start: running v{CurrentVersion}, expected v{version}. Download the latest version from trueaxis.nl.";
            }
            if (status == "success")
            {
                Status(dir.Length > 0 ? $"Updated to v{version} in {dir}" : $"Updated to v{version}", Tone.Success);
                SendTelemetry("update_completed", new JObj { ["target_version"] = version, ["install_dir"] = dir, ["target"] = s.Str("target") });
            }
            else if (status == "failed")
            {
                Status(message.Length > 0 ? message : "Update failed; previous version restored", Tone.Error);
                SendTelemetry("update_failed", new JObj { ["target_version"] = version, ["message"] = message });
            }
        }
        finally
        {
            try
            {
                File.Delete(Paths.UpdateState);
                File.Delete(Paths.UpdateState + ".bak");
            }
            catch { }
        }
    }

    /// <summary>The update button: one click installs, checking first when no update is known yet.</summary>
    public void UpdateButton()
    {
        if (_updateBusy) return;
        if (_updateAvailable) InstallUpdate();
        else CheckForUpdates(quiet: false, install: true);
    }

    /// <summary>
    /// Download the new setup, verify size and SHA-256, then hand over: the setup waits for this process to exit,
    /// replaces the exe, writes update_state.json and starts the new version.
    /// </summary>
    public void InstallUpdate()
    {
        if (_updateBusy || _manifest == null) return;
        var m = _manifest;
        try
        {
            if (m.Bool("update_blocked")) throw new InvalidOperationException(m.Str("update_block_reason") is { Length: > 0 } r ? r : "Manual website download required");
            if (CompareVersions(m.Str("version"), CurrentVersion) <= 0) throw new InvalidOperationException("No newer update is available");
            var min = m.Str("min_supported_version", "0");
            var autoMin = m.Str("auto_update_min_version", min);
            if (CompareVersions(CurrentVersion, min) < 0) throw new InvalidOperationException("This version is too old for automatic update; download from the website");
            if (CompareVersions(CurrentVersion, autoMin) < 0) throw new InvalidOperationException("Automatic update is not supported from this version; download from the website");
        }
        catch (Exception e)
        {
            Status("Update failed: " + e.Message, Tone.Error);
            return;
        }

        _updateBusy = true;
        _updateProgress = 0.02;
        Notify(nameof(UpdateBusy), nameof(UpdateProgress));
        Status("Downloading update...", Tone.Muted);
        var target = Path.Combine(Path.GetTempPath(), $"TrueAxisSetup-{m.Str("version")}-{Guid.NewGuid():N}.exe");
        Task.Run(() =>
        {
            try
            {
                var shown = -1;
                Download(m.Str("download_url"), target, m["size"] is long size ? size : -1, p => Ui(() =>
                {
                    _updateProgress = 0.05 + p * 0.85;
                    Notify(nameof(UpdateProgress));
                    var pct = (int)(p * 100);
                    if (pct == shown) return;
                    shown = pct;
                    Status($"Downloading v{m.Str("version")}... {pct}%", Tone.Muted);
                }));
                var sha = m.Str("sha256");
                if (sha.Length > 0 && !string.Equals(Sha256(target), sha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Downloaded update failed verification");
                Ui(() => HandOver(target, m));
            }
            catch (Exception e)
            {
                Log.Write("[UPDATE] " + e);
                try { File.Delete(target); }
                catch { }
                Ui(() =>
                {
                    _updateBusy = false;
                    _updateProgress = 0;
                    Notify(nameof(UpdateBusy), nameof(UpdateProgress));
                    Status("Update failed: " + e.Message, Tone.Error);
                    SendTelemetry("update_failed", new JObj { ["target_version"] = m.Str("version"), ["message"] = e.Message });
                });
            }
        });
    }

    void HandOver(string setup, JObj _)
    {
        _updateProgress = 1;
        Notify(nameof(UpdateProgress));
        Status("Restarting now...", Tone.Muted);
        // Let the progress line finish its sweep before the window goes
        After(600, () => StartSetup(setup));
    }

    void StartSetup(string setup)
    {
        PrepareExit();
        var dir = Paths.SelfDir;
        var args = new StringBuilder("/VERYSILENT /UPDATE");
        args.Append($" /WAITPID={Process.GetCurrentProcess().Id}");
        args.Append($" /INSTALLDIR=\"{dir.TrimEnd('\\')}\"");
        args.Append($" /LOG=\"{Path.Combine(Paths.Local, "update.log")}\"");
        try
        {
            Process.Start(new ProcessStartInfo(setup, args.ToString()) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception e)
        {
            Status("Update failed: " + e.Message, Tone.Error);
            _updateBusy = false;
            Notify(nameof(UpdateBusy));
            return;
        }
        ExitRequested?.Invoke();
    }

    /// <summary>Raised when the app should close (update handover).</summary>
    public event Action? ExitRequested;
#endif

    static void Download(string url, string path, long expected, Action<double> progress)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = UserAgent;
        req.Timeout = 30000;
        req.ReadWriteTimeout = 60000;
        using var resp = (HttpWebResponse)req.GetResponse();
        var total = resp.ContentLength > 0 ? resp.ContentLength : expected;
        using var input = resp.GetResponseStream()!;
        using var output = File.Create(path);
        var buffer = new byte[81920];
        long done = 0;
        int n;
        var last = Environment.TickCount;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, n);
            done += n;
            if (total > 0 && Environment.TickCount - last > 100)
            {
                last = Environment.TickCount;
                progress(Math.Min(1, done / (double)total));
            }
        }
        if (expected > 0 && done != expected) throw new InvalidDataException("Downloaded update has the wrong size");
        progress(1);
    }

#if !COMP
    static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var f = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }

    public void OpenDownloadPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_manifest?.Str("download_url") is { Length: > 0 } u ? u : DownloadPage) { UseShellExecute = true });
        }
        catch { }
    }

#endif
    // ---- ViGEm ----

    void UpdateVigemStatus()
    {
        VigemInstalled = VirtualPad.DriverAvailable();
        Notify(nameof(VigemInstalled));
        if (VigemInstalled) Status("ViGEm driver detected", Tone.Success);
        else
        {
            _vigemStatus = "not installed";
            Notify(nameof(VigemStatus));
            Status("ViGEm driver not found", Tone.Warning);
            VigemMissing?.Invoke();
        }
    }

    /// <summary>Download the ViGEmBus installer and run it with its own prompts.</summary>
    public void InstallVigem()
    {
        void SetStatus(string s) => Ui(() =>
        {
            _vigemStatus = s;
            Notify(nameof(VigemStatus));
        });
        Task.Run(() =>
        {
            var path = Path.Combine(Path.GetTempPath(), "ViGEmBus_Setup.exe");
            try
            {
                SetStatus("Downloading ViGEm driver...");
                Download(VigemUrl, path, -1, _ => { });
                SetStatus("Launching ViGEm installer...");
                using (var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }))
                    p?.WaitForExit(300000);
                if (VirtualPad.DriverAvailable())
                {
                    Ui(() =>
                    {
                        VigemInstalled = true;
                        Notify(nameof(VigemInstalled));
                        Status("ViGEm driver installed", Tone.Success);
                    });
                    SetStatus("installed");
                }
                else SetStatus("Installation complete. Please restart your computer if prompted.");
            }
            catch (Exception e)
            {
                Log.Write("ViGEm installation failed: " + e.Message);
                SetStatus("Installation failed: " + e.Message);
            }
            finally
            {
                try { File.Delete(path); }
                catch { }
            }
        });
    }

    // ---- telemetry (same events and payloads as 4.x) ----

    static string InstallId()
    {
        if (Json.LoadWithBackup(Paths.InstallId) is JObj o && o.Str("install_id").Trim() is { Length: > 0 } id) return id;
        var created = Guid.NewGuid().ToString();
        try { Json.SaveAtomic(Paths.InstallId, new JObj { ["install_id"] = created, ["created_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }); }
        catch (Exception e) { Log.Write("Could not persist install id: " + e.Message); }
        return created;
    }

    static bool TelemetryOff => Environment.GetEnvironmentVariable("TRUEAXIS_DISABLE_TELEMETRY") == "1";

    JObj BasePayload(string ev, JObj? details) => new()
    {
        ["schema"] = 1L,
        ["app"] = "trueaxis",
        ["channel"] = Channel,
        ["platform"] = Platform,
        ["version"] = CurrentVersion,
        ["event"] = ev,
        ["install_id"] = _installId,
        ["sent_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        ["details"] = details ?? new JObj(),
    };

    void SendTelemetry(string ev, JObj? details = null, Action? onSuccess = null)
    {
        if (TelemetryOff) return;
        var payload = BasePayload(ev, details);
        Task.Run(() =>
        {
            var (ok, error) = Post(SiteBases.Select(b => b + "/api/telemetry"), payload, 5000);
            if (ok) onSuccess?.Invoke();
            else Log.Write($"Telemetry '{ev}' failed: {error}");
        });
    }

    /// <summary>Context gathered on the UI thread (names) plus the device inventory from the input thread.</summary>
    JObj ContextDetails()
    {
        var vendor = HardwareVendor();
        return new JObj
        {
            ["selected_device"] = CurrentDeviceName(),
            ["profile"] = _currentProfile,
            ["device_count"] = 0L,
            ["devices"] = new List<object?>(),
            ["protocols"] = new List<object?>(),
            ["hardware_vendor"] = vendor,
            ["hardware_supported"] = vendor is "logitech" or "moza",
            ["hardware_reason"] = DeviceCategory() switch { "no_device" => "no_device", "gamepad" => "gamepad_only", _ => vendor + "_detected" },
            ["device_category"] = DeviceCategory(),
            ["profile_source"] = _profileSource,
            ["steering_range"] = (long)_steeringRange,
            ["center_spring"] = Math.Round(_centerSpring, 3),
            ["theme"] = _themeMode,
            ["running"] = _running,
        };
    }

    void SendStartupTelemetry()
    {
        if (TelemetryOff) return;
        var details = ContextDetails();
        Task.Run(() =>
        {
            AddInventory(details);
            var state = Json.LoadWithBackup(Paths.TelemetryState) as JObj ?? new JObj();
            var versionKey = "version_seen:" + CurrentVersion;
            void Save(string key, object value)
            {
                lock (_rangeLog)
                {
                    var current = Json.LoadWithBackup(Paths.TelemetryState) as JObj ?? new JObj();
                    current[key] = value;
                    current["updated_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    try { Json.SaveAtomic(Paths.TelemetryState, current); }
                    catch (Exception e) { Log.Write("Could not save telemetry state: " + e.Message); }
                }
            }
            if (!state.Bool("install_sent")) SendTelemetry("install", null, () => Save("install_sent", true));
            if (!state.Bool(versionKey))
                SendTelemetry("version_seen", new JObj { ["previous_version"] = state.Str("last_version") }, () =>
                {
                    Save(versionKey, true);
                    Save("last_version", CurrentVersion);
                });
            SendTelemetry("app_start", details);
        });
    }

    void SendPresenceTelemetry()
    {
        if (TelemetryOff) return;
        var details = ContextDetails();
        details["heartbeat_interval_ms"] = 300000L;
        Task.Run(() =>
        {
            AddInventory(details);
            SendTelemetry("heartbeat", details);
        });
    }

    static void AddInventory(JObj details)
    {
        if (!InputHub.Instance.Ready) return;
        try
        {
            var devices = InputHub.Instance.Inventory();
            details["device_count"] = (long)devices.Count;
            details["devices"] = devices.Cast<object?>().ToList();
        }
        catch { }
    }

    public void SendHardwareReport(bool auto)
    {
        var task = HardwareSnapshotAsync();
        task.ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            var report = t.Result;
            report["schema"] = 1L;
            report["app"] = "trueaxis";
            report["channel"] = Channel;
            report["platform"] = Platform;
            report["appVersion"] = CurrentVersion;
            report["install_id"] = _installId;
            report["reportedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            report["auto"] = auto;
            var (ok, error) = Post(SiteBases.Select(b => b + "/api/hardware-range-report"), report, 8000);
            HardwareReportStatus = ok ? "Hardware report sent" : "Could not send hardware report";
            Ui(() => HardwareReportChanged?.Invoke());
            if (!auto) Status(ok ? "Hardware report sent" : "Could not send hardware report: " + error, ok ? Tone.Success : Tone.Warning);
        }, TaskScheduler.Default);
    }

    public string HardwareReportStatus { get; private set; } = "";
    public event Action? HardwareReportChanged;
}
