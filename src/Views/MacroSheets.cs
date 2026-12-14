using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using TrueAxis.Core;
using TrueAxis.Engine;

namespace TrueAxis.Views;

/// <summary>Send range commands to the wheel and record whether the real lock changed.</summary>
public partial class HardwareSheet : Sheet
{
    int _pending;
    readonly List<JObj> _results = new();

    public HardwareSheet()
    {
        InitializeComponent();
        B.HardwareReportChanged += OnReport;
    }

    public override void OnOpened() => Refresh();
    public override void OnClosed() => B.HardwareReportChanged -= OnReport;

    void OnReport() => CopyStatus.Text = B.HardwareReportStatus;

    async void Refresh()
    {
        Message.Text = "Checking the wheel...";
        var s = await B.HardwareSnapshotAsync();
        Selected.Text = s.Str("selectedDevice");
        var protocols = string.Join(", ", (s.Arr("protocols") ?? new List<object?>()).OfType<string>());
        Provider.Text = s.Str("provider") + (protocols.Length > 0 ? $" ({protocols})" : "");
        Message.Text = s.Str("message");
        TestButton.IsEnabled = s.Bool("supported");
    }

    async void Run(int degrees, bool modeSwitch = false)
    {
        CopyStatus.Text = "";
        var entry = await B.RunRangeTestAsync(degrees, modeSwitch);
        _pending = entry.Int("requested");
        AddResult(entry);
        ConfirmText.Text = $"Did the real wheel lock change near {_pending}°?";
        ConfirmPanel.Visibility = Visibility.Visible;
        Refresh();
    }

    void AddResult(JObj entry)
    {
        _results.Insert(0, entry);
        ResultsEmpty.Visibility = Visibility.Collapsed;
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        line.Text = $"{entry.Str("time")}  {entry.Str("status")}";
        line.SetResourceReference(TextBlock.ForegroundProperty, entry.Bool("ok") ? "Text" : "Text2");
        Results.Children.Insert(0, line);
    }

    void Confirm(string answer)
    {
        if (_pending <= 0) return;
        B.RecordRangeConfirmation(_pending, answer);
        AddResult(new JObj { ["time"] = DateTime.Now.ToString("HH:mm:ss"), ["status"] = "Physical lock confirmation: " + answer, ["ok"] = answer == "yes" });
        _pending = 0;
        ConfirmPanel.Visibility = Visibility.Collapsed;
        CopyStatus.Text = "Confirmation saved";
    }

    void Test_Click(object sender, RoutedEventArgs e) => Run(B.SteeringRange);
    void Set270_Click(object sender, RoutedEventArgs e) => Run(270);
    void Set900_Click(object sender, RoutedEventArgs e) => Run(900);
    void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();
    void Mode_Click(object sender, RoutedEventArgs e) => Run(B.SteeringRange, modeSwitch: true);
    void Yes_Click(object sender, RoutedEventArgs e) => Confirm("yes");
    void No_Click(object sender, RoutedEventArgs e) => Confirm("no");
    void SkipConfirm_Click(object sender, RoutedEventArgs e) => Confirm("skip");

    void Send_Click(object sender, RoutedEventArgs e)
    {
        CopyStatus.Text = "Sending hardware report...";
        B.SendHardwareReport(auto: false);
    }

    async void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(await B.HardwareReportTextAsync());
            CopyStatus.Text = "Hardware report copied";
        }
        catch (Exception ex)
        {
            CopyStatus.Text = "Could not copy report: " + ex.Message;
        }
    }
}

#if !COMP
/// <summary>Every macro, with play, trigger and delete.</summary>
public partial class MacrosSheet : Sheet
{
    public MacrosSheet()
    {
        InitializeComponent();
        B.MacrosChanged += Build;
        Build();
    }

    public override void OnClosed() => B.MacrosChanged -= Build;

    void Build()
    {
        List.Children.Clear();
        var macros = B.MacroList();
        Empty.Visibility = macros.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var m in macros)
        {
            var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8) };
            var stack = new StackPanel();
            var head = new Grid();
            head.Children.Add(new TextBlock { Text = m.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 90, 0) });
            var kind = new TextBlock { Text = m.Type == "custom" ? "Custom" : "Recorded", Style = (Style)FindResource("T.Muted"), HorizontalAlignment = HorizontalAlignment.Right };
            head.Children.Add(kind);
            stack.Children.Add(head);
            var unit = m.Type == "custom" ? "steps" : "frames";
            var meta = $"{m.Duration:0.##}s  ·  {m.Frames} {unit}  ·  {m.Created}";
            stack.Children.Add(new TextBlock { Text = meta, Style = (Style)FindResource("T.Muted"), Margin = new Thickness(0, 3, 0, 0) });
            var output = "Output: " + m.Outputs + (m.Unmapped.Length > 0 ? " | Unmapped: " + m.Unmapped : "");
            var outText = new TextBlock { Text = output, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
            outText.SetResourceReference(TextBlock.ForegroundProperty, m.Unmapped.Length > 0 ? "Warning" : "Text2");
            stack.Children.Add(outText);
            if (m.Triggers.Count > 0)
                stack.Children.Add(new TextBlock { Text = "Trigger: " + string.Join(", ", m.Triggers.Select(t => t.Replace("+", " + "))), Style = (Style)FindResource("T.Sub"), Margin = new Thickness(0, 3, 0, 0) });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var name = m.Name;
            actions.Children.Add(Action("Play", "Btn.Primary", () =>
            {
                Close();
                B.PlayMacro(name);
            }, "Needs emulation to be active"));
            actions.Children.Add(Action("Set trigger", "Btn", () => Show(new TriggerSheet(name)), "Start it with a button combination"));
            actions.Children.Add(Action("Delete", "Btn.Ghost", () => B.DeleteMacro(name)));
            stack.Children.Add(actions);
            card.Child = stack;
            List.Children.Add(card);
        }
    }

    Button Action(string text, string style, Action click, string? tip = null)
    {
        var b = new Button { Content = text, Style = (Style)FindResource(style), Height = 28, Margin = new Thickness(0, 0, 6, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    void Custom_Click(object sender, RoutedEventArgs e) => Show(new CustomMacroSheet());
}

/// <summary>Capture a button combination for a macro. Buttons add up until cleared.</summary>
public partial class TriggerSheet : Sheet
{
    readonly string _macro;
    readonly SortedSet<int> _combo = new();
    readonly Backend.ButtonCapture _capture = new(B);

    public TriggerSheet(string macro)
    {
        InitializeComponent();
        _macro = macro;
        Heading.Text = "Trigger for " + macro;
    }

    public override void Frame()
    {
        var before = _combo.Count;
        foreach (var b in _capture.PressedButtons()) _combo.Add(b);
        if (_combo.Count == before) return;
        Captured.Text = string.Join(" + ", _combo.Select(B.ButtonName));
        SetButton.IsEnabled = true;
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        B.ClearMacroTriggers(_macro);
        Show(new MacrosSheet());
    }

    void Set_Click(object sender, RoutedEventArgs e)
    {
        B.SetMacroTrigger(string.Join("+", _combo), _macro);
        Show(new MacrosSheet());
    }
}

/// <summary>Build a macro from hold, tap, wait, press and release steps.</summary>
public partial class CustomMacroSheet : Sheet
{
    readonly List<MacroAction> _actions = new();

    public CustomMacroSheet()
    {
        InitializeComponent();
        Build();
    }

    public void AddAction(MacroAction a)
    {
        _actions.Add(a);
        Build();
    }

    void Build()
    {
        Steps.Children.Clear();
        NoSteps.Visibility = _actions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < _actions.Count; i++)
        {
            var index = i;
            var a = _actions[i];
            var row = new Grid { Margin = new Thickness(6, 2, 2, 2) };
            var text = char.ToUpperInvariant(a.Type[0]) + a.Type.Substring(1);
            if (a.Buttons.Length > 0) text += " " + string.Join(" + ", a.Buttons.Select(b => B.ButtonName(b)));
            if (a.Type is "hold" or "tap" or "wait") text += $"  ·  {a.Duration} ms";
            row.Children.Add(new TextBlock { Text = $"{i + 1}.  {text}", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 30, 0) });
            var remove = new Button { Style = (Style)FindResource("IconBtn.Small"), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Remove step" };
            remove.Content = new Path { Style = (Style)FindResource("Ico"), Data = (Geometry)FindResource("I.Close") };
            remove.Click += (_, _) =>
            {
                _actions.RemoveAt(index);
                Build();
            };
            row.Children.Add(remove);
            Steps.Children.Add(row);
        }
    }

    void Add_Click(object sender, RoutedEventArgs e) => Show(new ActionSheet((string)((Button)sender).Tag, this));

    void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        _actions.Clear();
        Build();
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Show(new MacrosSheet());

    void Create_Click(object sender, RoutedEventArgs e)
    {
        if (B.CreateCustomMacro(NameBox.Text, _actions)) Show(new MacrosSheet());
    }
}

/// <summary>One custom macro step: which buttons and for how long.</summary>
public partial class ActionSheet : Sheet
{
    static readonly int[] Presets = { 10, 25, 50, 100, 250, 500, 1000, 2000 };
    readonly string _type;
    readonly CustomMacroSheet _parent;
    readonly SortedSet<int> _buttons = new();
    readonly Backend.ButtonCapture _capture = new(B);

    public ActionSheet(string type, CustomMacroSheet parent)
    {
        InitializeComponent();
        _type = type;
        _parent = parent;
        Heading.Text = type switch
        {
            "hold" => "Hold buttons",
            "tap" => "Tap buttons",
            "wait" => "Wait",
            "press" => "Press buttons",
            _ => "Release buttons",
        };
        ButtonPart.Visibility = type == "wait" ? Visibility.Collapsed : Visibility.Visible;
        DurationPart.Visibility = type is "hold" or "tap" or "wait" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var p in Presets)
        {
            var chip = new Button { Content = p >= 1000 ? $"{p / 1000}s" : $"{p}ms", Style = (Style)FindResource("Btn"), Height = 26, FontSize = 12, Margin = new Thickness(0, 0, 6, 6) };
            chip.Click += (_, _) => DurationBox.Text = p.ToString();
            PresetPanel.Children.Add(chip);
        }
        AddButton.IsEnabled = type == "wait";
    }

    /// <summary>Each new press toggles that button in the selection.</summary>
    public override void Frame()
    {
        if (_type == "wait") return;
        var pressed = _capture.PressedButtons();
        var changed = false;
        foreach (var b in pressed)
        {
            if (!_buttons.Remove(b)) _buttons.Add(b);
            changed = true;
        }
        if (!changed) return;
        Selected.Text = _buttons.Count == 0 ? "No buttons selected" : string.Join(" + ", _buttons.Select(B.ButtonName));
        AddButton.IsEnabled = _buttons.Count > 0;
    }

    void ClearSel_Click(object sender, RoutedEventArgs e)
    {
        _buttons.Clear();
        Selected.Text = "No buttons selected";
        AddButton.IsEnabled = _type == "wait";
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Show(_parent);

    void Add_Click(object sender, RoutedEventArgs e)
    {
        int.TryParse(DurationBox.Text.Trim(), out var ms);
        ms = Math.Max(0, Math.Min(300000, ms));
        if (DurationPart.Visibility != Visibility.Visible) ms = 0;
        _parent.AddAction(new MacroAction(_type, _buttons.ToArray(), ms));
        Show(_parent);
    }
}
#endif
