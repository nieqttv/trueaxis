using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TrueAxis.Core;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>
/// TrueAxis.exe --shot out.png [drive|wheel|setup] [dark|light] [sheet] [live] [2x]: renders the window offscreen to a
/// PNG, with no saving and no network, to check layouts without the app running. live reads the real settings and
/// controllers (read only); 2x renders at double resolution for the website.
/// </summary>
public static class Shot
{
    public static void Run(string path, string[] args)
    {
        var app = Application.Current;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var theme = args.Contains("dark") ? "dark" : "light";
        ThemeManager.Init(theme);
        var backend = new Backend(app.Dispatcher);
        var live = args.Contains("live");
        if (live) backend.StartReadOnly();
        // device:<part of the name> picks that controller once the list is in
        var pick = args.FirstOrDefault(a => a.StartsWith("device:", StringComparison.OrdinalIgnoreCase))?.Substring(7);
        if (live && !string.IsNullOrEmpty(pick))
        {
            var select = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            select.Tick += (_, _) =>
            {
                select.Stop();
                var i = backend.Devices.ToList().FindIndex(d => d.IndexOf(pick, StringComparison.OrdinalIgnoreCase) >= 0);
                if (i >= 0) backend.SelectDevice(i);
            };
            select.Start();
        }
        var window = new MainWindow(backend)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        window.Show();
        if (args.Contains("wheel")) window.TabWheel.IsChecked = true;
        if (args.Contains("setup")) window.TabSetup.IsChecked = true;
        // Built when it opens, so it shows the device picked by then
        Func<Sheet?> make = () => args.FirstOrDefault(a => a.EndsWith("Sheet", StringComparison.Ordinal)) switch
        {
            "InspectorSheet" => new InspectorSheet(),
            "ButtonsSheet" => new ButtonsSheet(),
            "PedalSheet" => new PedalSheet(),
            "CalibrationSheet" => new CalibrationSheet(),
            "VigemSheet" => new VigemSheet(),
#if !COMP
            "MacrosSheet" => new MacrosSheet(),
            "LimitSheet" => new LimitSheet(),
            "NeutralSheet" => new NeutralSheet(),
            "CustomMacroSheet" => new CustomMacroSheet(),
#endif
            "HardwareSheet" => new HardwareSheet(),
            "CurveSheet" => new CurveSheet(),
            _ => null,
        };
        // In live mode the sheet opens once the device is picked
        if (!live) Open();
        else
        {
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
            later.Tick += (_, _) => { later.Stop(); Open(); };
            later.Start();
        }

        void Open()
        {
            if (make() is { } sheet) window.ShowSheet(sheet);
        }

        // Let fades finish before the capture
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(live ? 2400 : 600) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            var root = (FrameworkElement)window.Content;
            var dpi = VisualTreeHelper.GetDpi(window);
            var sx = args.Contains("2x") ? 2 : dpi.DpiScaleX;
            var sy = args.Contains("2x") ? 2 : dpi.DpiScaleY;
            var w = (int)Math.Ceiling(root.ActualWidth * sx);
            var h = (int)Math.Ceiling(root.ActualHeight * sy);
            var bmp = new RenderTargetBitmap(w, h, 96 * sx, 96 * sy, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
            Environment.Exit(0);
        };
        wait.Start();
    }
}
