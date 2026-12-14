using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TrueAxis.Engine;

namespace TrueAxis.Views;

public partial class SetupPage : UserControl
{
    Backend? _b;
    bool _sync;
    int _recTick;

    public SetupPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_b != null) return;
            _b = MainWindow.Instance.Backend;
            _b.PropertyChanged += OnChanged;
            _b.SlotsChanged += BuildSlots;
            BuildSlots();
            SyncRecording();
        };
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Backend.MacroRecording):
            case nameof(Backend.MacroPlaying):
                SyncRecording();
                break;
            case nameof(Backend.Running):
            case nameof(Backend.Devices):
            case "":
            case null:
                BuildSlots();
                SyncRecording();
                break;
        }
    }

    void SyncRecording()
    {
        if (_b == null) return;
        RecordRow.Tag = _b.MacroRecording ? "Recording... click to stop" : "";
        RecordRow.IsEnabled = !_b.MacroPlaying;
        RecordPanel.Visibility = _b.MacroRecording ? Visibility.Visible : Visibility.Collapsed;
        if (_b.MacroRecording) Frame();
    }

    /// <summary>Live recording feedback, about 12 times a second.</summary>
    public void Frame()
    {
        if (_b == null || !_b.MacroRecording || ++_recTick % 5 != 0) return;
        var s = _b.RecordingStatus();
        RecDevice.Text = "Recording: " + s.Device;
        RecHeld.Text = "Pressed now: " + s.Held;
        RecOutputs.Text = "Captured output: " + s.Outputs;
        RecUnmapped.Text = s.Unmapped.Length > 0 ? $"Unmapped buttons: {s.Unmapped}. Assign these in Button mapping, then record again." : "";
        RecUnmapped.Visibility = s.Unmapped.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecStats.Text = $"{s.Seconds:0.0}s - {s.Frames} samples";
    }

    // ---- slots ----

    void BuildSlots()
    {
        if (_b == null) return;
        _sync = true;
        SlotList.Children.Clear();
        foreach (var slot in _b.Slots)
            SlotList.Children.Add(SlotRow(slot));
        var active = _b.Slots[_b.ActiveSlot];
        CombinedCheck.IsChecked = active.CombinedMode;
        PedalRow.Visibility = active.CombinedMode ? Visibility.Visible : Visibility.Collapsed;
        PedalCombo.ItemsSource = _b.Devices.ToList();
        PedalCombo.SelectedIndex = _b.Devices.ToList().FindIndex(d => d.StartsWith(active.PedalDevice + " (ID:"));
        _sync = false;
    }

    FrameworkElement SlotRow(SlotInfo slot)
    {
        var isActive = slot.Active;
        var running = isActive && _b!.Running;
        var grid = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, MinHeight = 52 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bg = new Border { Opacity = isActive ? 1 : 0 };
        bg.SetResourceReference(Border.BackgroundProperty, "Hover");
        Grid.SetColumnSpan(bg, 2);
        grid.Children.Add(bg);
        var bar = new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Visibility = isActive ? Visibility.Visible : Visibility.Collapsed };
        bar.SetResourceReference(Border.BackgroundProperty, "Text");
        grid.Children.Add(bar);

        var text = new StackPanel { Margin = new Thickness(28, 8, 8, 8), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = slot.DeviceName, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { Text = $"Slot {slot.Index + 1}  ·  {slot.Profile}", Style = (Style)FindResource("T.Muted"), Margin = new Thickness(0, 2, 0, 0) };
        text.Children.Add(sub);
        if (slot.CombinedMode)
        {
            var combined = new TextBlock { Text = "Combined: pedals from " + (slot.PedalDevice.Length > 0 ? slot.PedalDevice : "not chosen"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            combined.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
            text.Children.Add(combined);
        }
        grid.Children.Add(text);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(right, 1);
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, running ? "Success" : "Text3");
        right.Children.Add(dot);
        right.Children.Add(new TextBlock { Text = running ? "Active" : "Idle", Style = (Style)FindResource("Value"), Margin = new Thickness(8, 0, 0, 0) });
        Button? remove = null;
        if (slot.Index > 0)
        {
            remove = new Button { Style = (Style)FindResource("IconBtn.Small"), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Remove slot", Opacity = 0 };
            remove.Content = new Path { Style = (Style)FindResource("Ico"), Data = (Geometry)FindResource("I.Close") };
            remove.Click += (_, _) => _b!.RemoveSlot(slot.Index);
            right.Children.Add(remove);
        }
        grid.Children.Add(right);

        grid.MouseEnter += (_, _) =>
        {
            if (!isActive) bg.Opacity = 0.6;
            if (remove != null) remove.Opacity = 1;
        };
        grid.MouseLeave += (_, _) =>
        {
            if (!isActive) bg.Opacity = 0;
            if (remove != null) remove.Opacity = 0;
        };
        grid.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && remove != null && remove.IsAncestorOf(d)) return;
            _b!.SetActiveSlot(slot.Index);
        };
        return grid;
    }

    void Combined_Click(object sender, RoutedEventArgs e) => _b?.SetSlotCombinedMode(_b.ActiveSlot, CombinedCheck.IsChecked == true);

    void Pedal_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_sync || _b == null || PedalCombo.SelectedIndex < 0) return;
        _b.SetSlotPedalDevice(_b.ActiveSlot, PedalCombo.SelectedIndex);
    }

    void AddSlot_Click(object sender, RoutedEventArgs e) => _b?.AddSlot();

    // ---- rows ----

    void Buttons_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new ButtonsSheet());
    void Wizard_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new PedalSheet());
    void Macros_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new MacrosSheet());
    void Neutral_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new NeutralSheet());
    void Limit_Click(object sender, RoutedEventArgs e) => MainWindow.Instance.ShowSheet(new LimitSheet());

    void Hide_Click(object sender, RoutedEventArgs e)
    {
        if (HidePanel.Visibility == Visibility.Visible) HidePanel.Visibility = Visibility.Collapsed;
        else ShowHidHide(null);
    }

    void HideAction_Click(object sender, RoutedEventArgs e)
    {
        if (HideAction.Tag is not HidHide.Option option) return;
        if (option.Action == "Get HidHide")
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "https://github.com/nefarius/HidHide/releases/latest") { UseShellExecute = true });
            }
            catch (Win32Exception) { HideText.Text = "Open github.com/nefarius/HidHide/releases in your browser."; }
            return;
        }
        ShowHidHide(option);
    }

    async void ShowHidHide(HidHide.Option? apply)
    {
        var joy = _b?.Selected;
        HideRow.IsEnabled = false;
        HideAction.Visibility = Visibility.Collapsed;
        HidePanel.Visibility = Visibility.Visible;
        HideText.Text = "Checking HidHide...";
        try
        {
            var option = await System.Threading.Tasks.Task.Run(() => HidHide.Check(joy, apply));
            HideText.Text = (option.Device.Length > 0 ? joy?.Name + "\n" : "") + option.Text;
            HideAction.Content = option.Action;
            HideAction.Tag = option;
            if (option.Action.Length > 0) HideAction.Visibility = Visibility.Visible;
        }
        catch (System.Exception ex)
        {
            HideText.Text = ex is System.InvalidOperationException || ex is System.IO.InvalidDataException
                ? ex.Message : "Check HidHide Configuration Client, then reopen this panel to retry or undo.";
        }
        finally
        {
            HideRow.IsEnabled = true;
            HidePanel.BringIntoView();
        }
    }

    void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_b == null) return;
        if (_b.MacroRecording) _b.StopMacroRecording();
        else MainWindow.Instance.ShowSheet(new PromptSheet("Record macro", "Name this macro", "Start recording", name => _b.StartMacroRecording(name)));
    }
}
