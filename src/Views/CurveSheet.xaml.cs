using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>
/// Draw the steering curve like Wooting's analog curves: presets, or points dragged into any shape. The curve is
/// mirrored for the other side, applies while dragging, and a dot shows where the wheel is on it right now.
/// </summary>
public partial class CurveSheet : Sheet
{
    const double Hit = 9;

    List<CurvePoint> _pts = new();
    readonly List<Ellipse> _handles = new();
    readonly Polyline _curve = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
    readonly Line _diagonal = new() { StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 4 }, IsHitTestVisible = false };
    readonly Line _guide = new() { StrokeThickness = 1, IsHitTestVisible = false };
    readonly Ellipse _dot = new() { Width = 9, Height = 9, IsHitTestVisible = false };
    readonly List<Line> _grid = new();
    int _drag = -1;
    double _lastIn = double.NaN;

    public CurveSheet()
    {
        InitializeComponent();
        foreach (var name in new[] { "linear", "smooth", "aggressive", "s-curve", Curves.Custom })
        {
            var chip = new RadioButton { Style = (Style)FindResource("Seg"), Content = Curves.Label(name), Tag = name, GroupName = "CurvePreset" };
            chip.Click += (_, _) =>
            {
                B.SetCurvePreset(name);
                Load();
            };
            PresetBar.Children.Add(chip);
        }
        for (var i = 1; i < 4; i++)
        {
            _grid.Add(Brushed(new Line { StrokeThickness = 1, IsHitTestVisible = false }, "Border"));
            _grid.Add(Brushed(new Line { StrokeThickness = 1, IsHitTestVisible = false }, "Border"));
        }
        foreach (var l in _grid) Area.Children.Add(l);
        Area.Children.Add(Brushed(_diagonal, "BorderStrong"));
        Area.Children.Add(Brushed(_guide, "BorderStrong"));
        Area.Children.Add(Brushed(_curve, "Text"));
        _dot.SetResourceReference(Shape.FillProperty, "Text");
        Area.Children.Add(_dot);
        Load();
    }

    static T Brushed<T>(T shape, string brush) where T : Shape
    {
        shape.SetResourceReference(Shape.StrokeProperty, brush);
        return shape;
    }

    double W => Math.Max(1, Area.ActualWidth);
    double H => Math.Max(1, Area.ActualHeight);
    Point ToScreen(double x, double y) => new(x * W, (1 - y) * H);

    void Load()
    {
        _pts = B.CurvePoints;
        foreach (RadioButton chip in PresetBar.Children) chip.IsChecked = (string)chip.Tag == B.CurveName;
        Draw();
    }

    void Draw()
    {
        for (var i = 0; i < 3; i++)
        {
            var t = (i + 1) / 4.0;
            Set(_grid[i * 2], ToScreen(t, 0), ToScreen(t, 1));
            Set(_grid[i * 2 + 1], ToScreen(0, t), ToScreen(1, t));
        }
        Set(_diagonal, ToScreen(0, 0), ToScreen(1, 1));

        var line = new PointCollection(129);
        for (var i = 0; i <= 128; i++)
        {
            var x = i / 128.0;
            line.Add(ToScreen(x, B.CurveAt(x)));
        }
        _curve.Points = line;

        while (_handles.Count < _pts.Count)
        {
            var e = new Ellipse { Width = 12, Height = 12, StrokeThickness = 2, Cursor = Cursors.SizeAll };
            e.SetResourceReference(Shape.FillProperty, "Surface");
            e.SetResourceReference(Shape.StrokeProperty, "Text");
            _handles.Add(e);
            Area.Children.Add(e);
        }
        while (_handles.Count > _pts.Count)
        {
            Area.Children.Remove(_handles[_handles.Count - 1]);
            _handles.RemoveAt(_handles.Count - 1);
        }
        for (var i = 0; i < _pts.Count; i++)
        {
            var p = ToScreen(_pts[i].X, _pts[i].Y);
            var h = _handles[i];
            var size = i == _drag ? 14 : 12;
            h.Width = h.Height = size;
            // Endpoints only move up and down
            h.Cursor = i == 0 || i == _pts.Count - 1 ? Cursors.SizeNS : Cursors.SizeAll;
            Canvas.SetLeft(h, p.X - size / 2.0);
            Canvas.SetTop(h, p.Y - size / 2.0);
        }
        _lastIn = double.NaN;
    }

    static void Set(Line l, Point a, Point b)
    {
        l.X1 = a.X;
        l.Y1 = a.Y;
        l.X2 = b.X;
        l.Y2 = b.Y;
    }

    public override void Frame()
    {
        var x = Math.Abs(B.SteerBeforeCurve());
        if (Math.Abs(x - _lastIn) < 0.0005) return;
        _lastIn = x;
        var y = B.CurveAt(x);
        var p = ToScreen(x, y);
        Canvas.SetLeft(_dot, p.X - _dot.Width / 2);
        Canvas.SetTop(_dot, p.Y - _dot.Height / 2);
        Set(_guide, ToScreen(x, 0), p);
        Readout.Text = $"{x * 100:0}% in, {y * 100:0}% out";
    }

    int HandleAt(Point m)
    {
        for (var i = _pts.Count - 1; i >= 0; i--)
        {
            var p = ToScreen(_pts[i].X, _pts[i].Y);
            if (Math.Abs(p.X - m.X) <= Hit && Math.Abs(p.Y - m.Y) <= Hit) return i;
        }
        return -1;
    }

    (double X, double Y) FromScreen(Point m) => (Math.Max(0, Math.Min(1, m.X / W)), Math.Max(0, Math.Min(1, 1 - m.Y / H)));

    void Area_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var m = e.GetPosition(Area);
        var hit = HandleAt(m);
        if (e.ClickCount == 2 && hit < 0)
        {
            // Add a point where the curve is, between its neighbours
            var (x, _) = FromScreen(m);
            if (_pts.Count >= Curves.MaxPoints) return;
            var at = _pts.FindIndex(p => p.X > x);
            if (at <= 0) return;
            if (x - _pts[at - 1].X < Curves.MinGap || _pts[at].X - x < Curves.MinGap) return;
            _pts.Insert(at, new CurvePoint(x, B.CurveAt(x)));
            Apply();
            hit = at;
        }
        if (hit < 0) return;
        _drag = hit;
        Area.CaptureMouse();
        Draw();
        e.Handled = true;
    }

    void Area_MouseMove(object sender, MouseEventArgs e)
    {
        var m = e.GetPosition(Area);
        if (_drag < 0)
        {
            Area.Cursor = HandleAt(m) >= 0 ? null : Cursors.Cross;
            return;
        }
        var (x, y) = FromScreen(m);
        var last = _pts.Count - 1;
        if (_drag == 0) x = 0;
        else if (_drag == last) x = 1;
        else x = Math.Max(_pts[_drag - 1].X + Curves.MinGap, Math.Min(_pts[_drag + 1].X - Curves.MinGap, x));
        // Steering never turns back: a point stays between its neighbours' heights
        var low = _drag > 0 ? _pts[_drag - 1].Y : 0;
        var high = _drag < last ? _pts[_drag + 1].Y : 1;
        y = Math.Max(low, Math.Min(high, y));
        _pts[_drag] = new CurvePoint(Math.Round(x, 3), Math.Round(y, 3));
        Apply();
    }

    void Area_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        Area.ReleaseMouseCapture();
        Draw();
    }

    void Area_RightUp(object sender, MouseButtonEventArgs e)
    {
        var hit = HandleAt(e.GetPosition(Area));
        if (hit <= 0 || hit >= _pts.Count - 1) return;
        _pts.RemoveAt(hit);
        Apply();
    }

    void Apply()
    {
        B.SetCurvePoints(_pts);
        _pts = B.CurvePoints;
        foreach (RadioButton chip in PresetBar.Children) chip.IsChecked = (string)chip.Tag == B.CurveName;
        Draw();
    }

    void Area_SizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    void Reset_Click(object sender, RoutedEventArgs e)
    {
        B.SetCurvePreset("linear");
        Load();
    }
}
