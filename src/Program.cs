using System.Linq;
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using TrueAxis.Core;

namespace TrueAxis;

public static class Program
{
    static Mutex? _single;

    [STAThread]
    public static int Main(string[] args)
    {
        // Libraries travel inside the exe; load them from memory
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            using var s = typeof(Program).Assembly.GetManifestResourceStream($"lib/{name}.dll");
            if (s == null) return null;
            var bytes = new byte[s.Length];
            s.Read(bytes, 0, bytes.Length);
            return Assembly.Load(bytes);
        };

#if COMP
        var setup = false;
#else
        // Setup and uninstall run without the single-instance lock; silent setup has no window at all
        if (Install.IsSilent(args)) return Install.RunSilent(args);
        var setup = Install.IsSetup(args) || Install.IsUninstall(args);
#endif

        // --shot only renders to a PNG, so it may run beside the real app
        if (!setup && !args.Contains("--shot"))
        {
            _single = new Mutex(true, @"Local\" + Paths.AppName + ".App", out var first);
            if (!first)
            {
                // Bring the running copy to the front instead of starting a second one
                SingleInstance.SignalShow();
                return 0;
            }
        }

        var app = new App { StartupArgs = args, SetupMode = setup };
        app.InitializeComponent();
        var code = app.Run();
        GC.KeepAlive(_single);
        return code;
    }
}
