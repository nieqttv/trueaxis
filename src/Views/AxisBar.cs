using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TrueAxis.Views;

/// <summary>
/// A live input bar: label, rounded track with the 4.x silver gradient fill, percentage. Drawn directly, redrawn only on
/// change. The fill eases toward the input over a few milliseconds (display only; the controller output is not touched).
/// </summary>
public sealed class AxisBar : FrameworkElement
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(AxisBar), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    const double Ease = 0.012; // seconds; the 4.x bars eased over 50 ms
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    double _target, _value, _last;
    int _percent = -1;
    LinearGradientBrush? _fill;
    bool _fillDark;
    FormattedText? _labelText, _valueText;

    public AxisBar()
    {
        Height = 30;
        SnapsToDevicePixels = true;
    }

    public double Value
    {
        get => _target;
        set
        {
            _target = Math.Max(0, Math.Min(1, value));
            var now = Clock.Elapsed.TotalSeconds;
            var dt = Math.Min(0.05, now - _last);
            _last = now;
            var v = _value + (_target - _value) * (1 - Math.Exp(-dt / Ease));
            if (Math.Abs(_target - v) < 0.0005) v = _target;
            if (Math.Abs(v - _value) < 0.0002) return;
            _value = v;
            var p = (int)Math.Round(_target * 100);
            if (p != _percent)
            {
                _percent = p;
                _valueText = null;
            }
            InvalidateVisual();
        }
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == LabelProperty) _labelText = null;
    }

    FormattedText Text(string s, double size, Brush brush, FontWeight weight) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)FindResource("Ui"), FontStyles.Normal, weight, FontStretches.Normal), size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var text2 = (Brush)FindResource("Text2");
        var text3 = (Brush)FindResource("Text3");
        var track = (Brush)FindResource("Hover");
        var fill = SilverFill();

        _labelText ??= Text(Label, 12.5, text2, FontWeights.SemiBold);
        _valueText ??= Text(Math.Max(0, _percent) + "%", 11.5, text3, FontWeights.Normal);
        dc.DrawText(_labelText, new Point(0, (h - _labelText.Height) / 2));
        dc.DrawText(_valueText, new Point(w - _valueText.Width, (h - _valueText.Height) / 2));

        const double left = 76, right = 46, barH = 10;
        var trackW = Math.Max(0, w - left - right);
        var y = (h - barH) / 2;
        dc.DrawRoundedRectangle(track, null, new Rect(left, y, trackW, barH), barH / 2, barH / 2);
        var fw = trackW * _value;
        if (fw > 0.5) dc.DrawRoundedRectangle(fill, null, new Rect(left, y, Math.Max(barH, fw), barH), barH / 2, barH / 2);
    }

    /// <summary>The 4.x "silver" fill: dark, light, mid grey across the filled part.</summary>
    Brush SilverFill()
    {
        var dark = Core.ThemeManager.IsDark;
        if (_fill != null && _fillDark == dark) return _fill;
        _fillDark = dark;
        _fill = new LinearGradientBrush(new GradientStopCollection
        {
            new(Rgb(dark ? 0x1c1c1c : 0x3f3f3f), 0),
            new(Rgb(dark ? 0xa6a6a6 : 0x9c9c9c), 0.5),
            new(Rgb(dark ? 0x5f5f5f : 0x6e6e6e), 1),
        }, new Point(0, 0), new Point(1, 0));
        _fill.Freeze();
        return _fill;
    }

    static Color Rgb(int v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    /// <summary>Theme brushes changed: redraw with the new ones.</summary>
    public void Restyle()
    {
        _labelText = _valueText = null;
        _fill = null;
        InvalidateVisual();
    }
}
