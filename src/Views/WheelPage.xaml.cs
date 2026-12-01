using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrueAxis.Engine;

namespace TrueAxis.Views;

public partial class WheelPage : UserControl
{
    static readonly int[] PresetValues = { 270, 360, 540, 720, 900, 1080 };
    Backend? _b;

    public WheelPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_b != null) return;
            _b = MainWindow.Instance.Backend;
            _b.PropertyChanged += OnChanged;
            BuildPresets();
            Sync();
        };
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Backend.SteeringRange) or nameof(Backend.MaxSteeringRange) or nameof(Backend.CenterSpring)
            or nameof(Backend.MozaHas) or nameof(Backend.MozaLightMode) or "" or null)
        {
            if (e.PropertyName is nameof(Backend.MaxSteeringRange) or "" or null) BuildPresets();
            Sync();
        }
    }

    void BuildPresets()
    {
        Presets.Children.Clear();
        foreach (var p in PresetValues)
        {
            if (_b != null && p > _b.MaxSteeringRange) continue;
            var chip = new RadioButton { Style = (Style)FindResource("Preset"), Content = p + "°", Tag = p, GroupName = "RangePresets", Margin = new Thickness(0, 0, 6, 6) };
            chip.Click += (_, _) => _b?.SetSteeringRange(p);
            Presets.Children.Add(chip);
        }
    }

    void Sync()
    {
        if (_b == null) return;
        var deg = _b.SteeringRange;
        foreach (RadioButton chip in Presets.Children) chip.IsChecked = (int)chip.Tag == deg;
        RangeHint.Text = deg <= 270 ? "Tight range - very responsive, good for arcade racing"
            : deg <= 540 ? "Medium range - balanced feel for most games"
            : deg <= 900 ? "Full range - realistic sim racing feel"
            : deg <= 1080 ? "Extended range - requires matching wheel hardware support"
            : "Direct drive range - requires vendor hardware support";
        SpringPanel.Visibility = _b.HardwareCapable ? Visibility.Visible : Visibility.Collapsed;
        SpringHint.Visibility = _b.CenterSpring > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var panel in new[] { ForcePanel, LightsPanel })
        {
            var rows = panel.Children.OfType<DockPanel>().ToList();
            foreach (var row in rows) row.Visibility = _b.MozaHas(int.Parse((string)row.Tag)) ? Visibility.Visible : Visibility.Collapsed;
            panel.Visibility = rows.Any(r => r.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (RadioButton mode in LightModes.Children) mode.IsChecked = Math.Abs(TagValue(mode) - _b.MozaLightMode) < 0.01;
    }

    static double TagValue(FrameworkElement e) => double.Parse((string)e.Tag, CultureInfo.InvariantCulture);

    void Effect_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetMozaEffect((int)TagValue((Slider)sender), e.NewValue);
    }

    void HandsOff_Click(object sender, RoutedEventArgs e) => _b?.SetMozaEffect(6, HandsOff.IsChecked == true ? 1 : 0);

    void LightMode_Click(object sender, RoutedEventArgs e) => _b?.SetMozaEffect(7, TagValue((RadioButton)sender));

    void TestLights_Click(object sender, RoutedEventArgs e) => _b?.TestLights();

    void Range_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetSteeringRange((int)e.NewValue);
    }

    void Spring_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetCenterSpring(e.NewValue);
    }

    void HardwareTest_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new HardwareSheet());
}
