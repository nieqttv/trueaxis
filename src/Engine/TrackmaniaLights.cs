using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;

namespace TrueAxis.Engine;

sealed class TrackmaniaLights
{
    const string MappingName = "ManiaPlanet_Telemetry";
    const double MaxRpm = 11000;
    readonly AutoResetEvent _changed = new(false);
    Thread? _thread;
    volatile bool _enabled, _stopping;

    public bool Enabled
    {
        set
        {
            if (_stopping || _enabled == value) return;
            _enabled = value;
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "Trackmania lights" };
                _thread.Start();
            }
            _changed.Set();
        }
    }

    public void Stop()
    {
        if (_stopping) return;
        _stopping = true;
        _changed.Set();
        _thread?.Join(500);
    }

    void Run()
    {
        while (!_stopping)
        {
            if (!_enabled)
            {
                _changed.WaitOne();
                continue;
            }

            using var game = FindGame();
            using var view = game == null ? null : OpenTelemetry();
            if (game != null && view != null) DriveLights(game, view);
            if (!_stopping && _enabled) _changed.WaitOne(1000);
        }
    }

    void DriveLights(Process game, MemoryMappedViewAccessor view)
    {
        var clock = Stopwatch.StartNew();
        long checkGameAt = 0;
        var driving = false;
        try
        {
            while (!_stopping && _enabled)
            {
                if (clock.ElapsedMilliseconds >= checkGameAt)
                {
                    if (game.HasExited) break;
                    checkGameAt = clock.ElapsedMilliseconds + 250;
                }

                for (var attempt = 0; attempt < 4; attempt++)
                {
                    var stamp = view.ReadUInt32(40);
                    var live = view.ReadInt32(44) == 2;
                    var rpm = view.ReadSingle(1212);
                    if (stamp != view.ReadUInt32(40)) continue;
                    if (live)
                    {
                        Wheel.SetMozaLeds(LightMask(rpm));
                        driving = true;
                    }
                    else if (driving)
                    {
                        Wheel.StopMozaLeds();
                        driving = false;
                    }
                    break;
                }

                _changed.WaitOne(16);
            }
        }
        finally
        {
            if (driving) Wheel.StopMozaLeds();
        }
    }

    static int LightMask(double rpm)
    {
        if (!(rpm > 0) || double.IsInfinity(rpm)) return 0;
        if (rpm >= MaxRpm * 0.97) return 0x83ff;
        return (1 << (int)Math.Ceiling(rpm * 10 / MaxRpm)) - 1;
    }

    static Process? FindGame()
    {
        var games = Process.GetProcessesByName("Trackmania");
        for (var i = 1; i < games.Length; i++) games[i].Dispose();
        return games.Length > 0 ? games[0] : null;
    }

    static MemoryMappedViewAccessor? OpenTelemetry()
    {
        try
        {
            using var mapping = MemoryMappedFile.OpenExisting(MappingName, MemoryMappedFileRights.Read);
            var view = mapping.CreateViewAccessor(0, 1220, MemoryMappedFileAccess.Read);
            var magic = new byte[32];
            view.ReadArray(0, magic, 0, magic.Length);
            if (Encoding.ASCII.GetString(magic).TrimEnd('\0') == MappingName &&
                view.ReadUInt32(32) == 3 && view.ReadUInt32(36) >= 1696) return view;
            view.Dispose();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
