using System.ComponentModel;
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
        if (e.PropertyName is nameof(Backend.SteeringRange) or nameof(Backend.MaxSteeringRange) or nameof(Backend.CenterSpring) or "" or null)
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
        SpringHint.Visibility = _b.CenterSpring > 0 ? Visibility.Visible : Visibility.Collapsed;
        MozaPanel.Visibility = _b.IsMoza ? Visibility.Visible : Visibility.Collapsed;
    }

    void Effect_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetMozaEffect(int.Parse((string)((Slider)sender).Tag), e.NewValue);
    }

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
