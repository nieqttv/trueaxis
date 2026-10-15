using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrueAxis.Core;
using TrueAxis.Engine;

namespace TrueAxis.Views;

public partial class DrivePage : UserControl
{
    Backend? _b;
    bool _sync;
    object? _devices;

    public DrivePage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_b != null) return;
            _b = MainWindow.Instance.Backend;
            _b.PropertyChanged += OnChanged;
            ThemeManager.Changed += () =>
            {
                SteerBar.Restyle();
                GasBar.Restyle();
                BrakeBar.Restyle();
                ClutchBar.Restyle();
            };
            SyncCombos();
        };
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Backend.Devices) or nameof(Backend.CurrentDeviceIndex) or nameof(Backend.CurrentProfile) or "" or null)
            SyncCombos();
    }

    void SyncCombos()
    {
        if (_b == null) return;
        _sync = true;
        if (!ReferenceEquals(_devices, _b.Devices))
        {
            _devices = _b.Devices;
            DeviceCombo.ItemsSource = _b.Devices.ToList();
        }
        DeviceCombo.SelectedIndex = _b.CurrentDeviceIndex < _b.Devices.Count ? _b.CurrentDeviceIndex : -1;
        ProfileCombo.SelectedItem = _b.CurrentProfile;
        // Profiles are axis layouts of real controllers; the mouse has none
        ProfilePanel.Visibility = _b.MouseSelected ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(DevicePanel, _b.MouseSelected ? 3 : 1);
        InvertRow.Visibility = _b.MouseSelected ? Visibility.Collapsed : Visibility.Visible;
        _sync = false;
    }

    /// <summary>One frame of live values.</summary>
    public void Frame((double Steer, double Gas, double Brake, double Clutch) v)
    {
        SteerBar.Value = v.Steer;
        GasBar.Value = v.Gas;
        BrakeBar.Value = v.Brake;
        if (ClutchBar.IsVisible) ClutchBar.Value = v.Clutch;
    }

    void Device_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_sync || _b == null || DeviceCombo.SelectedIndex < 0) return;
        if (DeviceCombo.SelectedIndex != _b.CurrentDeviceIndex || _b.Selected == null) _b.SelectDevice(DeviceCombo.SelectedIndex);
        SyncCombos();
    }

    void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_sync || _b == null || ProfileCombo.SelectedItem is not string p) return;
        _b.SelectProfile(p);
    }

    void Curve_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new CurveSheet());
    void Refresh_Click(object sender, RoutedEventArgs e) => _b?.RefreshDevices();
    void Inspector_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new InspectorSheet());
    void InvertGas_Click(object sender, RoutedEventArgs e) => _b?.SetInvertGas(((CheckBox)sender).IsChecked == true);
    void InvertBrake_Click(object sender, RoutedEventArgs e) => _b?.SetInvertBrake(((CheckBox)sender).IsChecked == true);
    void InvertClutch_Click(object sender, RoutedEventArgs e) => _b?.SetInvertClutch(((CheckBox)sender).IsChecked == true);
    void DisableClutch_Click(object sender, RoutedEventArgs e) => _b?.DisableClutch();
    void Square_Click(object sender, RoutedEventArgs e) => _b?.SetSquareInput(((CheckBox)sender).IsChecked == true);
    void Deadzone_Click(object sender, RoutedEventArgs e) => _b?.SetDeadzoneEnabled(((CheckBox)sender).IsChecked == true);

    void SquareArea_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetSquareArea(e.NewValue);
    }

    void Deadzone_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetDeadzone(e.NewValue);
    }
}
