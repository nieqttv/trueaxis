using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>The mouse and keyboard's settings. Takes the Wheel tab's place while that device is selected.</summary>
public partial class MousePage : UserControl
{
    Backend? _b;

    public MousePage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_b != null) return;
            _b = MainWindow.Instance.Backend;
            _b.PropertyChanged += OnChanged;
            Sync();
        };
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Backend.MousePosition) or "" or null) Sync();
    }

    void Sync()
    {
        if (_b == null) return;
        VelocityMode.IsChecked = !_b.MousePosition;
        PositionMode.IsChecked = _b.MousePosition;
        WindowRow.Visibility = _b.MousePosition ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = _b.MousePosition
            ? "Steering follows the mouse and stays where you leave it. Pausing and resuming recenters it."
            : "Steering follows how fast the mouse moves and centers when it stops.";
    }

    void Mode_Click(object sender, RoutedEventArgs e) => _b?.SetMousePosition(PositionMode.IsChecked == true);

    void Sensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetMouseSensitivity(e.NewValue);
    }

    void Window_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) _b?.SetMouseWindow((int)e.NewValue);
    }

    void Lock_Click(object sender, RoutedEventArgs e) => _b?.SetMouseLockCursor(((CheckBox)sender).IsChecked == true);
    void Block_Click(object sender, RoutedEventArgs e) => _b?.SetMouseBlockBound(((CheckBox)sender).IsChecked == true);
    void Buttons_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new ButtonsSheet());
}
