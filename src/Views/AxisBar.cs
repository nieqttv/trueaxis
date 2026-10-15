using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TrueAxis.Views;

/// <summary>A live input bar: label, rounded track with a fill, percentage. Drawn directly, redrawn only on change.</summary>
public sealed class AxisBar : FrameworkElement
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(AxisBar), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    double _value;
    int _percent = -1;
    FormattedText? _labelText, _valueText;

    public AxisBar()
    {
        Height = 30;
        SnapsToDevicePixels = true;
    }

    public double Value
    {
        get => _value;
        set
        {
            var v = Math.Max(0, Math.Min(1, value));
            if (Math.Abs(v - _value) < 0.0015) return;
            _value = v;
            var p = (int)Math.Round(v * 100);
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
        var fill = (Brush)FindResource("Accent");

        _labelText ??= Text(Label, 12.5, text2, FontWeights.SemiBold);
        _valueText ??= Text(Math.Max(0, _percent) + "%", 11.5, text3, FontWeights.Normal);
        dc.DrawText(_labelText, new Point(0, (h - _labelText.Height) / 2));
        dc.DrawText(_valueText, new Point(w - _valueText.Width, (h - _valueText.Height) / 2));

        const double left = 76, right = 46, barH = 8;
        var trackW = Math.Max(0, w - left - right);
        var y = (h - barH) / 2;
        dc.DrawRoundedRectangle(track, null, new Rect(left, y, trackW, barH), barH / 2, barH / 2);
        var fw = trackW * _value;
        if (fw > 0.5) dc.DrawRoundedRectangle(fill, null, new Rect(left, y, Math.Max(barH, fw), barH), barH / 2, barH / 2);
    }

    /// <summary>Theme brushes changed: redraw with the new ones.</summary>
    public void Restyle()
    {
        _labelText = _valueText = null;
        InvalidateVisual();
    }
}
