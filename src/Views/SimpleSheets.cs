using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>Ask for one line of text.</summary>
public partial class PromptSheet : Sheet
{
    readonly Action<string> _ok;

    public PromptSheet(string title, string hint, string action, Action<string> ok, string text = "")
    {
        InitializeComponent();
        _ok = ok;
        Heading.Text = title;
        Hint.Text = hint;
        OkButton.Content = action;
        Input.Text = text;
    }

    public override void OnOpened() => Dispatcher.BeginInvoke(new Action(() => Input.Focus()), System.Windows.Threading.DispatcherPriority.Input);

    void Input_TextChanged(object sender, TextChangedEventArgs e) => OkButton.IsEnabled = Input.Text.Trim().Length > 0;

    void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && OkButton.IsEnabled) Ok_Click(sender, e);
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        var text = Input.Text.Trim();
        if (text.Length == 0) return;
        Close();
        _ok(text);
    }
}

/// <summary>The ViGEmBus driver is missing.</summary>
public partial class VigemSheet : Sheet
{
    public VigemSheet()
    {
        InitializeComponent();
    }

    void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        B.InstallVigem();
    }

    public override void Frame()
    {
        if (B.VigemInstalled) Close();
        else if (!InstallButton.IsEnabled && B.VigemStatus.StartsWith("Installation", StringComparison.Ordinal)) InstallButton.IsEnabled = true;
    }
}

#if !COMP
/// <summary>Capture the button that centers steering while held.</summary>
public partial class NeutralSheet : Sheet
{
    readonly Backend.ButtonCapture _capture = new(B);
    int _captured = -1;

    public NeutralSheet()
    {
        InitializeComponent();
        ClearButton.IsEnabled = B.NeutralButton >= 0;
    }

    public override void Frame()
    {
        var pressed = _capture.PressedButtons();
        if (pressed.Count == 0 || pressed[0] == _captured) return;
        _captured = pressed[0];
        Captured.Text = "Captured: " + B.ButtonName(_captured);
        UseButton.IsEnabled = true;
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        B.SetNeutralButton(-1);
        Close();
    }

    void Use_Click(object sender, RoutedEventArgs e)
    {
        B.SetNeutralButton(_captured);
        Close();
    }
}

/// <summary>Capture the steering limit button, its maximum and mode.</summary>
public partial class LimitSheet : Sheet
{
    readonly Backend.ButtonCapture _capture = new(B);
    int _captured = -1;

    public LimitSheet()
    {
        InitializeComponent();
        ClearButton.IsEnabled = B.SteeringActionButton >= 0;
        MaxSlider.Value = B.SteeringActionMaxPercent;
        MaxText.Text = B.SteeringActionMaxPercent + "%";
        (B.SteeringActionMode == "toggle" ? ToggleMode : HoldMode).IsChecked = true;
        if (B.SteeringActionButton >= 0) Captured.Text = "Current: " + B.ButtonName(B.SteeringActionButton);
        SaveButton.IsEnabled = B.SteeringActionButton >= 0;
    }

    public override void Frame()
    {
        var pressed = _capture.PressedButtons();
        if (pressed.Count == 0 || pressed[0] == _captured) return;
        _captured = pressed[0];
        Captured.Text = "Captured: " + B.ButtonName(_captured);
        SaveButton.IsEnabled = true;
    }

    void Max_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MaxText != null) MaxText.Text = (int)e.NewValue + "%";
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        B.SetSteeringLimit(-1, B.SteeringActionMaxPercent, B.SteeringActionMode);
        Close();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var button = _captured >= 0 ? _captured : B.SteeringActionButton;
        B.SetSteeringLimit(button, (int)MaxSlider.Value, ToggleMode.IsChecked == true ? "toggle" : "hold");
        Close();
    }
}
#endif
