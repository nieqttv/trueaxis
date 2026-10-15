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
/// TrueAxis.exe --shot out.png [drive|wheel|setup] [dark|light] [sheet]: renders the window offscreen to a PNG, with
/// no input thread, no saving and no network, to check layouts without the app running.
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
        Sheet? sheet = args.FirstOrDefault(a => a.EndsWith("Sheet", StringComparison.Ordinal)) switch
        {
            "InspectorSheet" => new InspectorSheet(),
            "ButtonsSheet" => new ButtonsSheet(),
            "PedalSheet" => new PedalSheet(),
            "CalibrationSheet" => new CalibrationSheet(),
            "VigemSheet" => new VigemSheet(),
            "MacrosSheet" => new MacrosSheet(),
            "LimitSheet" => new LimitSheet(),
            "NeutralSheet" => new NeutralSheet(),
            "CustomMacroSheet" => new CustomMacroSheet(),
            "HardwareSheet" => new HardwareSheet(),
            _ => null,
        };
        if (sheet != null) window.ShowSheet(sheet);

        // Let fades finish before the capture
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            var root = (FrameworkElement)window.Content;
            var dpi = VisualTreeHelper.GetDpi(window);
            var w = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
            var h = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
            var bmp = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
            Environment.Exit(0);
        };
        wait.Start();
    }
}
