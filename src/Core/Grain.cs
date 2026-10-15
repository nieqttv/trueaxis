using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TrueAxis.Core;

/// <summary>
/// Static film grain, as in Taelo: a tiled 192px noise bitmap drawn over the whole window, built at the monitor DPI
/// so one noise pixel is one device pixel.
/// </summary>
public static class Grain
{
    const int Size = 192;
    static readonly float[] Noise = BuildNoise();

    public static double DpiScale { get; private set; } = 1;

    static float[] BuildNoise()
    {
        var rnd = new Random(20260926);
        var n = new float[Size * Size];
        for (var i = 0; i < n.Length; i++)
        {
            // Box-Muller: roughly Gaussian magnitudes, most pixels faint, a few specks stronger
            var u1 = 1.0 - rnd.NextDouble();
            var u2 = rnd.NextDouble();
            var g = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            n[i] = (float)Math.Min(1.0, Math.Abs(g) / 3.0);
        }
        return n;
    }

    public static void SetDpi(double scale)
    {
        if (Math.Abs(scale - DpiScale) < 0.001) return;
        DpiScale = scale;
        Refresh();
    }

    public static void Refresh()
    {
        var dark = ThemeManager.IsDark;
        var maxA = dark ? 11.0 : 15.0;
        var px = new byte[Size * Size * 4];
        for (var i = 0; i < Noise.Length; i++)
        {
            var a = (byte)Math.Round(Noise[i] * maxA);
            var c = dark ? a : (byte)0; // premultiplied: white specks in dark mode, black in light
            px[i * 4 + 0] = c;
            px[i * 4 + 1] = c;
            px[i * 4 + 2] = c;
            px[i * 4 + 3] = a;
        }

        var dpi = 96 * DpiScale;
        var bmp = BitmapSource.Create(Size, Size, dpi, dpi, PixelFormats.Pbgra32, null, px, Size * 4);
        bmp.Freeze();

        var dip = Size / DpiScale;
        var brush = new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.Fill,
            Viewport = new Rect(0, 0, dip, dip),
            ViewportUnits = BrushMappingMode.Absolute,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        brush.Freeze();
        Application.Current.Resources["GrainBrush"] = brush;
    }
}
