using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using TrueAxis.Core;
using TrueAxis.Engine;

namespace TrueAxis;

public partial class App : Application
{
    public string[] StartupArgs { get; set; } = Array.Empty<string>();
    public bool SetupMode { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Write("[UI] " + ex.Exception);
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) => ex.SetObserved();
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Write("[FATAL] " + ex.ExceptionObject);

        var args = StartupArgs;

#if !COMP
        // TrueAxisSetup.exe, or TrueAxis.exe --uninstall from Settings, Apps: only the setup window, always dark
        if (SetupMode)
        {
            ThemeManager.Set("dark");
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow = new SetupWindow(Install.IsUninstall(args));
            MainWindow.Show();
            return;
        }
#endif

        // Offscreen render of the window for checks without a display session
        if (args.Length >= 2 && args[0] == "--shot")
        {
            Views.Shot.Run(args[1], args.Skip(2).ToArray());
            return;
        }

#if !COMP
        Install.Refresh();
#endif
        var backend = new Backend(Dispatcher) { LaunchedFromStartup = args.Contains("--startup") };
        backend.Start();
        ThemeManager.Init(backend.ThemeMode);

        var minimized = args.Contains("--minimized") && backend.StartMinimized;
        var window = new MainWindow(backend);
        MainWindow = window;
        window.Launch(minimized);
    }
}
