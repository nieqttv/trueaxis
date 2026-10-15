using System;
using System.Collections.Generic;
using System.Linq;
using TrueAxis.Core;

namespace TrueAxis.Engine;

/// <summary>A point on the steering curve: input and output, both 0..1.</summary>
public readonly record struct CurvePoint(double X, double Y);

/// <summary>
/// Steering curves: the 4.x presets and custom curves drawn through points, like Wooting's analog curves. A custom curve
/// is a smooth monotone spline, so it never overshoots between points; the output step reads a sampled table.
/// </summary>
public static class Curves
{
    public const string Custom = "custom";
    public const int MaxPoints = 8;
    /// <summary>Points keep at least this much input apart, so the spline stays well behaved.</summary>
    public const double MinGap = 0.03;

    public static readonly string[] Presets = { "linear", "smooth", "aggressive", "s-curve" };

    public static string Label(string curve) => curve switch
    {
        "smooth" => "Smooth",
        "aggressive" => "Aggressive",
        "s-curve" => "S-curve",
        Custom => "Custom",
        _ => "Linear",
    };

    /// <summary>The 4.x preset formulas.</summary>
    public static double Preset(string curve, double x) => curve switch
    {
        "smooth" => Math.Pow(x, 0.7),
        "aggressive" => Math.Pow(x, 1.5),
        "s-curve" => x < 0.5 ? 2 * x * x : 1 - 2 * (1 - x) * (1 - x),
        _ => x,
    };

    /// <summary>Output for one input on a preset or custom curve.</summary>
    public static double Eval(string curve, IReadOnlyList<CurvePoint>? points, double x)
    {
        x = Math.Max(0, Math.Min(1, x));
        if (curve != Custom || points == null || points.Count < 2) return Preset(curve, x);
        return Spline(points, x);
    }

    public static double[] Lut(string curve, IReadOnlyList<CurvePoint>? points)
    {
        var lut = new double[1025];
        for (var i = 0; i < lut.Length; i++) lut[i] = Math.Max(0, Math.Min(1, Eval(curve, points, i / 1024.0)));
        return lut;
    }

    /// <summary>A preset as editable points, the start of a custom curve.</summary>
    public static List<CurvePoint> PointsFor(string curve) => curve switch
    {
        "smooth" => Sample(curve, 0, 0.25, 0.5, 0.75, 1),
        "aggressive" => Sample(curve, 0, 0.25, 0.5, 0.75, 1),
        "s-curve" => Sample(curve, 0, 0.25, 0.5, 0.75, 1),
        _ => Sample("linear", 0, 0.5, 1),
    };

    static List<CurvePoint> Sample(string curve, params double[] xs) => xs.Select(x => new CurvePoint(x, Preset(curve, x))).ToList();

    /// <summary>
    /// Fritsch-Carlson monotone cubic through the points: smooth like a spline, but it rises only where the points
    /// rise, so a flat stretch stays flat and the curve never bends back.
    /// </summary>
    static double Spline(IReadOnlyList<CurvePoint> p, double x)
    {
        var n = p.Count;
        if (x <= p[0].X) return p[0].Y;
        if (x >= p[n - 1].X) return p[n - 1].Y;
        var d = new double[n - 1];
        for (var k = 0; k < n - 1; k++) d[k] = (p[k + 1].Y - p[k].Y) / (p[k + 1].X - p[k].X);
        var m = new double[n];
        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (var k = 1; k < n - 1; k++) m[k] = d[k - 1] * d[k] <= 0 ? 0 : (d[k - 1] + d[k]) / 2;
        for (var k = 0; k < n - 1; k++)
        {
            if (d[k] == 0)
            {
                m[k] = m[k + 1] = 0;
                continue;
            }
            var a = m[k] / d[k];
            var b = m[k + 1] / d[k];
            var h = a * a + b * b;
            if (h > 9)
            {
                var t = 3 / Math.Sqrt(h);
                m[k] = t * a * d[k];
                m[k + 1] = t * b * d[k];
            }
        }
        var i = 0;
        while (x > p[i + 1].X) i++;
        var w = p[i + 1].X - p[i].X;
        var s = (x - p[i].X) / w;
        var s2 = s * s;
        var s3 = s2 * s;
        return (2 * s3 - 3 * s2 + 1) * p[i].Y + (s3 - 2 * s2 + s) * w * m[i]
             + (-2 * s3 + 3 * s2) * p[i + 1].Y + (s3 - s2) * w * m[i + 1];
    }

    /// <summary>
    /// A usable point list: sorted, inside 0..1, starting at input 0 and ending at input 1, never falling, spaced
    /// apart, at most <see cref="MaxPoints"/>. Anything unusable gives null.
    /// </summary>
    public static List<CurvePoint>? Normalize(object? data)
    {
        if (data is not List<object?> list) return null;
        var points = new List<CurvePoint>();
        foreach (var item in list)
        {
            if (item is not List<object?> { Count: >= 2 } pair) continue;
            var x = Json.ToDouble(pair[0], double.NaN);
            var y = Json.ToDouble(pair[1], double.NaN);
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) continue;
            points.Add(new CurvePoint(Math.Max(0, Math.Min(1, x)), Math.Max(0, Math.Min(1, y))));
        }
        return Tidy(points);
    }

    public static List<CurvePoint>? Tidy(IEnumerable<CurvePoint> input)
    {
        var points = input.OrderBy(p => p.X).ToList();
        if (points.Count < 2) return null;
        points[0] = points[0] with { X = 0 };
        points[points.Count - 1] = points[points.Count - 1] with { X = 1 };
        var tidy = new List<CurvePoint> { points[0] };
        for (var i = 1; i < points.Count; i++)
        {
            var p = points[i];
            var last = tidy[tidy.Count - 1];
            var end = i == points.Count - 1;
            if (!end && (p.X - last.X < MinGap || 1 - p.X < MinGap)) continue;
            if (end && tidy.Count > 1 && p.X - last.X < MinGap) tidy.RemoveAt(tidy.Count - 1);
            tidy.Add(p with { Y = Math.Max(tidy[tidy.Count - 1].Y, p.Y) });
        }
        while (tidy.Count > MaxPoints) tidy.RemoveAt(tidy.Count - 2);
        return tidy.Count >= 2 ? tidy : null;
    }

    public static List<object?> ToJson(IReadOnlyList<CurvePoint> points) =>
        points.Select(p => (object?)new List<object?> { Math.Round(p.X, 4), Math.Round(p.Y, 4) }).ToList();
}
