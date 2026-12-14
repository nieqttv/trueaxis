using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>Every axis of the selected device, live, with buttons to route it to steer, gas, brake or clutch.</summary>
public partial class InspectorSheet : Sheet
{
    readonly List<(ProgressBar Meter, TextBlock Assigned, Button[] Targets)> _rows = new();
    static readonly (string Label, string Target)[] Targets = { ("Steer", "steering"), ("Gas", "gas"), ("Brake", "brake"), ("Clutch", "clutch") };

    public InspectorSheet()
    {
        InitializeComponent();
        Build();
    }

    void Build()
    {
        Axes.Children.Clear();
        _rows.Clear();
        var count = B.NumAxes;
        Empty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < count; i++)
        {
            var axis = i;
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = "Axis " + i, Style = (Style)FindResource("RowLabel") });
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var meter = new ProgressBar { Style = (Style)FindResource("Meter") };
            var assigned = new TextBlock { Style = (Style)FindResource("T.Muted"), Margin = new Thickness(0, 3, 0, 0) };
            mid.Children.Add(meter);
            mid.Children.Add(assigned);
            Grid.SetColumn(mid, 1);
            grid.Children.Add(mid);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Grid.SetColumn(buttons, 2);
            var targets = new Button[Targets.Length];
            for (var t = 0; t < Targets.Length; t++)
            {
                var target = Targets[t].Target;
                var b = new Button { Content = Targets[t].Label, Height = 28, Padding = new Thickness(9, 0, 9, 0), FontSize = 12, Margin = new Thickness(4, 0, 0, 0) };
                b.Click += (_, _) =>
                {
                    B.SetAxisMapping(axis, target);
                    Sync();
                };
                targets[t] = b;
                buttons.Children.Add(b);
            }
            grid.Children.Add(buttons);
            Axes.Children.Add(grid);
            _rows.Add((meter, assigned, targets));
        }
        Sync();
    }

    void Sync()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            var a = B.AxisAssignment(i);
            _rows[i].Assigned.Text = a.Length > 0 ? a : "Unused";
            for (var t = 0; t < Targets.Length; t++)
                _rows[i].Targets[t].Style = (Style)FindResource(a.Split(',').Any(x => x.Trim() == Targets[t].Label) ? "Btn.Primary" : "Btn");
        }
    }

    public override void Frame()
    {
        if (B.NumAxes != _rows.Count) Build();
        var (axes, _) = B.Snapshot();
        for (var i = 0; i < _rows.Count && i < axes.Length; i++) _rows[i].Meter.Value = axes[i];
    }

    void Calibrate_Click(object sender, RoutedEventArgs e) => Show(new PedalSheet());

    void DisableClutch_Click(object sender, RoutedEventArgs e)
    {
        B.DisableClutch();
        Sync();
    }
}

/// <summary>One output per physical button. Changes apply at once, as in 4.x.</summary>
public partial class ButtonsSheet : Sheet
{
    readonly List<Border> _lights = new();
    readonly List<int> _rows = new();
    readonly bool _mouse;
    Backend.ButtonCapture? _capture;
    int _target = -1;
    readonly Dictionary<int, (Button Bind, Button Clear, TextBlock State)> _toggles = new();

    public ButtonsSheet()
    {
        InitializeComponent();
        _mouse = B.MouseSelected;
        AutoButton.Visibility = _mouse ? Visibility.Collapsed : Visibility.Visible;
        AddKeyButton.Visibility = _mouse ? Visibility.Visible : Visibility.Collapsed;
        Build();
    }

    void Build()
    {
        Rows.Children.Clear();
        _lights.Clear();
        _toggles.Clear();
        _rows.Clear();
        // The mouse and keyboard has hundreds of inputs: list the mouse buttons and the keys in use
        if (_mouse)
        {
            var mapped = B.ButtonMapping.Keys.Select(k => int.TryParse(k, out var i) ? i : -1);
            _rows.AddRange(MouseInput.Listed(mapped.Concat(B.InvertedButtons).Concat(B.InversionToggles.Select(t => t.Target))));
            Count.Text = "Mouse buttons and the keys you add";
        }
        else
        {
            var n = B.NumButtons;
            for (var i = 0; i < n; i++) _rows.Add(i);
            Count.Text = n == 1 ? "1 button available" : $"{n} buttons available";
        }
        foreach (var i in _rows) AddRow(i);
    }

    void AddRow(int i)
    {
        var index = i;
        var grid = new Grid { Margin = new Thickness(0, 0, 4, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_mouse ? 116 : 70) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var light = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
        light.SetResourceReference(Border.BackgroundProperty, "BorderStrong");
        grid.Children.Add(light);
        _lights.Add(light);
        var label = new TextBlock
        {
            Text = B.InputName(i), Style = (Style)FindResource("RowLabel"), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var combo = new ComboBox();
        var mouseSection = false;
        foreach (var o in Profiles.OutputNames)
        {
            if (o == Profiles.MouseHeader) mouseSection = true;
            // Pause and center only mean something for the mouse
            if (mouseSection && !_mouse) continue;
            combo.Items.Add(Profiles.IsHeader(o)
                ? new ComboBoxItem { Content = o.Trim('-', ' '), IsEnabled = false, FontSize = 11, FontWeight = FontWeights.SemiBold }
                : new ComboBoxItem { Content = o, Tag = o });
        }
        var current = B.GetButtonMapping(i);
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(x => x.Tag as string == current);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string output }) B.SetButtonMapping(index, output);
        };
        Grid.SetColumn(combo, 2);
        grid.Children.Add(combo);
        AddInversion(grid, i);
        Rows.Children.Add(grid);
    }

    void AddInversion(Grid grid, int i)
    {
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var invert = new CheckBox
        {
            Style = (Style)FindResource("Switch"), Content = "Invert", ToolTip = "Default inversion when this device loads",
            IsChecked = B.InvertedButtons.Contains(i), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        invert.Click += (_, _) => B.SetButtonInverted(i, invert.IsChecked == true);
        Grid.SetColumn(invert, 3);
        grid.Children.Add(invert);

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var panel = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        Grid.SetRow(panel, 1);
        Grid.SetColumn(panel, 2);
        Grid.SetColumnSpan(panel, 2);
        var bind = new Button { Style = (Style)FindResource("Btn.Ghost"), Height = 26, Padding = new Thickness(6, 0, 6, 0) };
        var clear = new Button { Style = (Style)FindResource("Btn.Ghost"), Content = "Clear", Height = 26 };
        var state = new TextBlock { Style = (Style)FindResource("T.Muted"), VerticalAlignment = VerticalAlignment.Center };
        bind.Click += (_, _) => Capture(i);
        clear.Click += (_, _) =>
        {
            B.SetInversionToggle(i, -1);
            Capture(null);
            SyncToggle(i);
        };
        panel.Children.Add(bind);
        panel.Children.Add(clear);
        panel.Children.Add(state);
        grid.Children.Add(panel);
        _toggles[i] = (bind, clear, state);
        SyncToggle(i);
    }

    void SyncToggle(int index)
    {
        var (bind, clear, state) = _toggles[index];
        var toggle = B.InversionToggles.FirstOrDefault(t => t.Target == index);
        bind.Content = _target == index ? "Press a button..." : toggle == null ? "Bind toggle" : "Toggle: " + B.InputName(toggle.Button);
        bind.ToolTip = "Press a physical button to switch inversion on or off";
        clear.Visibility = state.Visibility = toggle == null ? Visibility.Collapsed : Visibility.Visible;
        state.Text = B.IsButtonInverted(index) ? "Inverted" : "Normal";
    }

    void Capture(int? target)
    {
        if (_capture != null && target == _target) target = null;
        var previous = _target;
        _target = target ?? -1;
        _capture = target.HasValue ? new Backend.ButtonCapture(B) : null;
        AddKeyButton.Content = target == -1 ? "Press a key..." : "Add key";
        if (previous >= 0) SyncToggle(previous);
        if (_target >= 0) SyncToggle(_target);
    }

    public override void Frame()
    {
        var (_, buttons) = B.Snapshot();
        for (var r = 0; r < _lights.Count; r++)
        {
            var i = _rows[r];
            _lights[r].SetResourceReference(Border.BackgroundProperty, i < buttons.Length && buttons[i] ? "Text" : "BorderStrong");
        }
        var toggles = B.InversionToggles;
        for (var n = 0; n < toggles.Count; n++)
        {
            var target = toggles[n].Target;
            if (!_toggles.TryGetValue(target, out var row)) continue;
            var state = B.IsButtonInverted(target) ? "Inverted" : "Normal";
            if (row.State.Text != state) row.State.Text = state;
        }
        if (_capture == null) return;
        foreach (var i in _capture.PressedButtons())
        {
            if (_target >= 0)
            {
                B.SetInversionToggle(_target, i, _capture.NormallyClosed(i));
                Capture(null);
                break;
            }
            Capture(null);
            if (!_rows.Contains(i))
            {
                _rows.Add(i);
                AddRow(i);
            }
            break;
        }
    }

    void AddKey_Click(object sender, RoutedEventArgs e) => Capture(-1);

    void Auto_Click(object sender, RoutedEventArgs e) => Show(new PedalSheet());
}

/// <summary>The setup wizard's pedal part: released, fully pressed, released again for gas, brake and an optional clutch.</summary>
public partial class PedalSheet : Sheet
{
    int _step;
    bool _clutch;
    int _axisCount = -1;

    int Total => _clutch ? 9 : 6;
    int Phase => _step % 3;
    string PedalName => _step < 3 ? "throttle" : _step < 6 ? "brake" : "clutch";

    public PedalSheet()
    {
        InitializeComponent();
        Modal = true;
    }

    public override void OnOpened()
    {
        _step = 0;
        _clutch = false;
        ErrorText.Text = B.BeginPedalSetup();
        Sync();
    }

    public override void OnClosed() => B.CancelPedalSetup();

    void Sync()
    {
        var done = _step >= Total;
        StepText.Text = done ? "Pedals ready" : $"Step {_step + 1} of {Total}";
        Heading.Text = done ? "Pedals calibrated" : Phase == 1 ? $"Hold your {PedalName} fully down" : $"Release your {PedalName}";
        Body.Text = done
            ? (_clutch ? "Clutch will use Right Stick Y. Bind that axis to clutch in your game. Save to continue with button mapping."
                : "Save to continue with buttons, or add an optional clutch pedal. No exact wheel preset is needed for the pedals.")
            : Phase == 0 ? "Keep the pedals released and the wheel still, then capture the released position."
            : Phase == 1 ? "Move only this pedal. Hold it fully pressed and capture. Axis and direction are detected automatically; choose an axis below if several move together."
            : "Let the pedal return fully to rest, then confirm. This checks that released means 0%.";
        AxisChoice.Visibility = !done && Phase == 1 ? Visibility.Visible : Visibility.Collapsed;
        Meter.Visibility = !done && Phase != 0 ? Visibility.Visible : Visibility.Collapsed;
        ClutchButton.Visibility = _step == 6 && !_clutch ? Visibility.Visible : Visibility.Collapsed;
        CaptureButton.Content = done ? "Save pedals & set up buttons" : Phase == 2 ? "Confirm released" : "Capture position";
        AxisChoice.SelectedIndex = 0;
    }

    public override void Frame()
    {
        if (_step >= Total) return;
        var (count, value, _) = B.PedalSetupPreview(_step, AxisChoice.SelectedIndex - 1);
        if (count != _axisCount)
        {
            _axisCount = count;
            var keep = Math.Max(0, AxisChoice.SelectedIndex);
            AxisChoice.ItemsSource = new[] { "Detect automatically" }.Concat(Enumerable.Range(0, count).Select(i => "Axis " + i)).ToList();
            AxisChoice.SelectedIndex = Math.Min(keep, count);
        }
        Meter.Value = value;
    }

    void Clutch_Click(object sender, RoutedEventArgs e)
    {
        if (!B.EnableClutchSetup()) return;
        _clutch = true;
        Sync();
    }

    void Capture_Click(object sender, RoutedEventArgs e)
    {
        var error = B.CapturePedalSetup(_step, AxisChoice.SelectedIndex - 1);
        ErrorText.Text = error;
        if (error.Length > 0) return;
        if (_step >= Total)
        {
            Show(new CalibrationSheet());
            return;
        }
        _step++;
        Sync();
    }

    void Skip_Click(object sender, RoutedEventArgs e) => Show(new CalibrationSheet());
}

/// <summary>Press each Xbox button's counterpart in turn; the first pressed button is mapped to it.</summary>
public partial class CalibrationSheet : Sheet
{
    static readonly (string Name, string Prompt, string Desc)[] Sequence =
    {
        ("A (Cross)", "A / Cross", "Primary action button"),
        ("B (Circle)", "B / Circle", "Secondary action button"),
        ("X (Square)", "X / Square", "Alternative action button"),
        ("Y (Triangle)", "Y / Triangle", "Alternative action button"),
        ("LB (L1)", "Left bumper", "Left shoulder button"),
        ("RB (R1)", "Right bumper", "Right shoulder button"),
        ("Back (Share)", "Back / Share", "Menu or share button"),
        ("Start (Options)", "Start / Options", "Pause or options button"),
        ("LThumb (L3)", "Left stick press", "Press the left analog stick"),
        ("RThumb (R3)", "Right stick press", "Press the right analog stick"),
    };

    int _step;
    readonly Backend.ButtonCapture _capture = new(B);
    bool _waitRelease;
    int _stuck;
    DateTime _closeAt = DateTime.MaxValue;

    public CalibrationSheet()
    {
        InitializeComponent();
        Modal = true;
        Sync(Array.Empty<int>());
    }

    bool Done => _step >= Sequence.Length;

    void Sync(IReadOnlyList<int> pressed)
    {
        StepText.Text = Done ? "Complete" : $"Step {_step + 1} of {Sequence.Length}";
        Progress.Value = _step;
        Prompt.Text = Done ? "All set" : "Press: " + Sequence[_step].Prompt;
        Desc.Text = Done ? "All buttons are mapped." : _waitRelease ? "Now release the button..." : Sequence[_step].Desc;
        Detected.Text = pressed.Count > 0
            ? $"Button {pressed[0]} detected" + (pressed.Count > 1 ? $", +{pressed.Count - 1} other" : "")
            : Done ? "" : "Waiting for input...";
        SkipButton.Visibility = Done ? Visibility.Collapsed : Visibility.Visible;
        DoneButton.Content = Done ? "Done" : "Cancel";
        DoneButton.Style = (Style)FindResource(Done ? "Btn.Primary" : "Btn.Ghost");
    }

    void Advance()
    {
        _waitRelease = false;
        _stuck = 0;
        _step++;
        if (Done)
        {
            B.FinishCalibration();
            _closeAt = DateTime.UtcNow.AddMilliseconds(1500);
        }
        Sync(Array.Empty<int>());
    }

    int _tick;

    public override void Frame()
    {
        if (Done)
        {
            if (DateTime.UtcNow >= _closeAt) Close();
            return;
        }
        // 4.x checked every 50 ms; frames come every 16 ms
        if (++_tick % 3 != 0) return;
        var pressed = _capture.PressedButtons();
        if (_waitRelease)
        {
            if (!_capture.Held) Advance();
            // A button stuck down for 10 seconds moves on by itself
            else if (++_stuck > 200) Advance();
            return;
        }
        if (pressed.Count > 0)
        {
            B.CalibrateButton(pressed[0], Sequence[_step].Name);
            _waitRelease = true;
            _stuck = 0;
        }
        Sync(pressed);
    }

    void Skip_Click(object sender, RoutedEventArgs e) => Advance();

    void Done_Click(object sender, RoutedEventArgs e)
    {
        if (Done) B.FinishCalibration();
        Close();
    }
}
