using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using TrueAxis.Core;
using TrueAxis.Engine;
using TrueAxis.Views;

namespace TrueAxis;

public partial class MainWindow : Window
{
    public static MainWindow Instance { get; private set; } = null!;
    public Backend Backend { get; }

    bool _framing;
    Tray? _tray;
    bool _quitting;
    Sheet? _sheet;

    public MainWindow(Backend backend)
    {
        Instance = this;
        Backend = backend;
        DataContext = backend;
        InitializeComponent();
        Title = Paths.AppName;
        VersionText.Text = "v" + Backend.CurrentVersion;

        backend.PropertyChanged += OnBackendChanged;
        backend.VigemMissing += () => ShowSheet(new VigemSheet());
#if !COMP
        backend.ExitRequested += Quit;
#endif
        ThemeManager.Changed += SyncTheme;


        SourceInitialized += (_, _) => OnSourceInitialized();
        IsVisibleChanged += (_, _) => SyncVisibility();
        StateChanged += (_, _) => OnStateChanged();
        PreviewKeyDown += OnKey;

        SyncTheme();
        SyncHeader();
        SyncFooter();
        SyncStatus();
    }

    /// <summary>Show the window, or start in the tray or minimized when launched with Windows.</summary>
    public void Launch(bool minimized)
    {
        if (minimized && Backend.HideToTray)
        {
            new WindowInteropHelper(this).EnsureHandle();
            if (_tray != null) _tray.Visible = true;
            TrimMemory();
            return;
        }
        if (minimized) WindowState = WindowState.Minimized;
        Show();
    }

    void OnSourceInitialized()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetDwm(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, Native.DWMWCP_ROUND);
        Native.SetDwm(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ThemeManager.IsDark ? 1 : 0);
        Grain.SetDpi(VisualTreeHelper.GetDpi(this).DpiScaleX);
        var source = HwndSource.FromHwnd(hwnd)!;
        source.AddHook(Hook);
        _tray = new Tray(source);
        _tray.Open += ShowFromTray;
        _tray.Menu += ShowTrayMenu;
        _tray.SetTip(TrayTip());
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Grain.SetDpi(newDpi.DpiScaleX);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if ((uint)msg == SingleInstance.ShowMessage)
        {
            ShowFromTray();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ---- window state ----

    void OnStateChanged()
    {
        if (WindowState == WindowState.Minimized && Backend.HideToTray && !_quitting) HideToTray();
        SyncVisibility();
    }

    void HideToTray()
    {
        Hide();
        if (_tray != null) _tray.Visible = true;
        TrimMemory();
    }

    void ShowFromTray()
    {
        if (_tray != null) _tray.Visible = false;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void SyncVisibility()
    {
        var visible = IsVisible && WindowState != WindowState.Minimized;
        Backend.SetPreviewVisible(visible);
        SetFraming(visible);
    }

    /// <summary>Hand back pages the hidden window does not need; they come back when it is opened.</summary>
    static void TrimMemory()
    {
        try
        {
            GC.Collect();
            Native.SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    void ShowTrayMenu()
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open " + Paths.AppName };
        open.Click += (_, _) => ShowFromTray();
        var toggle = new MenuItem { Header = Backend.Running ? "Deactivate" : "Activate" };
        toggle.Click += (_, _) => Backend.ToggleMapping();
        var quit = new MenuItem { Header = "Quit" };
        quit.Click += (_, _) => Quit();
        menu.Items.Add(open);
        menu.Items.Add(toggle);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    string TrayTip() => Backend.Running ? Paths.AppName + ": active" : Paths.AppName;

    public void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        SetFraming(false);
        try { Backend.PrepareExit(); }
        catch (Exception e) { Log.Write("[EXIT] " + e.Message); }
        InputHub.Instance.Stop();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_quitting)
        {
            e.Cancel = true;
            Quit();
        }
    }

    // ---- live values ----

    // Live values follow the display's own frames (60, 144, 240 Hz...), only while they can be seen
    void SetFraming(bool on)
    {
        if (on == _framing) return;
        _framing = on;
        if (on) CompositionTarget.Rendering += OnRendering;
        else CompositionTarget.Rendering -= OnRendering;
    }

    void OnRendering(object? sender, EventArgs e) => OnFrame();

    void OnFrame()
    {
        if (DrivePage.IsVisible) DrivePage.Frame(Backend.Preview());
#if !COMP
        if (SetupPage.IsVisible) SetupPage.Frame();
#endif
        _sheet?.Frame();
    }

    // ---- backend changes ----

    void OnBackendChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Engine.Backend.StatusText):
            case nameof(Engine.Backend.StatusTone):
                SyncStatus();
                break;
            case nameof(Engine.Backend.Running):
                SyncHeader();
                SyncStatus();
                _tray?.SetTip(TrayTip());
                break;
            case nameof(Engine.Backend.SessionTime):
                SessionText.Text = Backend.SessionTime;
                break;
            case nameof(Engine.Backend.ThemeMode):
                ThemeManager.Set(Backend.ThemeMode);
                break;
            case nameof(Engine.Backend.AutoStart):
            case nameof(Engine.Backend.StartMinimized):
            case nameof(Engine.Backend.HideToTray):
#if !COMP
            case nameof(Engine.Backend.UpdateAvailable):
            case nameof(Engine.Backend.UpdateBusy):
            case nameof(Engine.Backend.LatestVersion):
            case nameof(Engine.Backend.UpdateProgress):
#endif
                SyncFooter();
                break;
            case "":
            case null:
                SyncTabs();
                SyncHeader();
                SyncFooter();
                SyncStatus();
                break;
        }
    }

    void SyncHeader()
    {
        var running = Backend.Running;
        ActivateButton.Content = running ? "Deactivate" : "Activate";
        ActivateButton.Style = (Style)FindResource(running ? "Btn" : "Btn.Primary");
    }

    void SyncTheme()
    {
        var dark = ThemeManager.IsDark;
        ThemeIcon.Data = (Geometry)FindResource(dark ? "I.Sun" : "I.Moon");
        ThemeButton.ToolTip = dark ? "Light mode" : "Dark mode";
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.SetDwm(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, dark ? 1 : 0);
        SyncStatus();
    }

    void SyncStatus()
    {
        StatusText.Text = Backend.StatusText;
        StatusText.ToolTip = Backend.StatusText.Length > 60 ? Backend.StatusText : null;
        var key = Backend.StatusTone switch
        {
            Tone.Success => "Success",
            Tone.Warning or Tone.Error => "Warning",
            _ => Backend.Running ? "Success" : "Text3",
        };
        StatusDot.SetResourceReference(Shape.FillProperty, key);
        if (Backend.Running)
        {
            if (StatusDot.Tag == null)
            {
                var pulse = new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
                StatusDot.BeginAnimation(OpacityProperty, pulse);
                StatusDot.Tag = pulse;
            }
        }
        else if (StatusDot.Tag != null)
        {
            StatusDot.BeginAnimation(OpacityProperty, null);
            StatusDot.Tag = null;
        }
    }

    void SyncFooter()
    {
        AutoStartToggle.IsChecked = Backend.AutoStart;
        AutoStartToggle.ToolTip = "Start with Windows: " + (Backend.AutoStart ? "on" : "off");
        MinimizedToggle.IsChecked = Backend.StartMinimized;
        MinimizedToggle.IsEnabled = Backend.AutoStart;
        MinimizedToggle.ToolTip = Backend.AutoStart ? "Start minimized: " + (Backend.StartMinimized ? "on" : "off") : "Start minimized (needs Start with Windows)";
        ToolTipService.SetShowOnDisabled(MinimizedToggle, true);
        TrayToggle.IsChecked = Backend.HideToTray;
        TrayToggle.ToolTip = "Minimize to tray: " + (Backend.HideToTray ? "on" : "off");
        // Only there when a newer build is out; one click installs it
#if !COMP
        var show = Backend.UpdateAvailable || Backend.UpdateBusy;
        UpdateButton.Visibility = UpdateSep.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsEnabled = !Backend.UpdateBusy;
        UpdateDot.Visibility = Backend.UpdateBusy ? Visibility.Collapsed : Visibility.Visible;
        UpdateBar.Visibility = Backend.UpdateBusy ? Visibility.Visible : Visibility.Collapsed;
        UpdateFill.Width = 18 * Math.Max(0, Math.Min(1, Backend.UpdateProgress));
        UpdateButton.ToolTip = Backend.UpdateBusy ? "Updating" : "Update to v" + Backend.LatestVersion;
        // The line sweeps smoothly toward the download progress
        var to = Backend.UpdateBusy ? ActualWidth * Backend.UpdateProgress : 0;
        if (to <= 0) UpdateLine.BeginAnimation(WidthProperty, null);
        else UpdateLine.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(250))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        });
        if (to <= 0) UpdateLine.Width = 0;
#endif
    }

    // ---- header and footer actions ----

    void Theme_Click(object sender, RoutedEventArgs e) => Backend.ToggleTheme();
    void Activate_Click(object sender, RoutedEventArgs e) => Backend.ToggleMapping();
    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Quit();
    void AutoStart_Click(object sender, RoutedEventArgs e) => Backend.SetAutoStart(AutoStartToggle.IsChecked == true);
    void Minimized_Click(object sender, RoutedEventArgs e) => Backend.SetStartMinimized(MinimizedToggle.IsChecked == true);
    void Tray_Click(object sender, RoutedEventArgs e) => Backend.SetHideToTray(TrayToggle.IsChecked == true);
    void Update_Click(object sender, RoutedEventArgs e)
    {
#if !COMP
        Backend.UpdateButton();
#endif
    }

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (DrivePage == null) return;
        ShowPages();
        Scroller.ScrollToTop();
        var page = TabDrive.IsChecked == true ? DrivePage : TabWheel.IsChecked == true ? (Backend.MouseSelected ? MousePage : WheelPage) : (UIElement)SetupPage;
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase() });
    }

    void ShowPages()
    {
        var mouse = Backend.MouseSelected;
        DrivePage.Visibility = TabDrive.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WheelPage.Visibility = TabWheel.IsChecked == true && !mouse ? Visibility.Visible : Visibility.Collapsed;
        MousePage.Visibility = TabWheel.IsChecked == true && mouse ? Visibility.Visible : Visibility.Collapsed;
        SetupPage.Visibility = TabSetup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The second tab is the wheel's hardware, or the mouse's settings while the mouse is the device.</summary>
    void SyncTabs()
    {
        TabWheel.Content = Backend.MouseSelected ? "Mouse" : "Wheel";
        ShowPages();
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export TrueAxis settings",
            FileName = Engine.Backend.DefaultExportName,
            InitialDirectory = Paths.Documents,
            Filter = "TrueAxis settings (*.json)|*.json|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == true) Backend.ExportSettings(dialog.FileName);
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import TrueAxis settings",
            InitialDirectory = Paths.Documents,
            Filter = "TrueAxis settings (*.json)|*.json|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == true) Backend.ImportSettings(dialog.FileName);
    }

    // ---- sheets ----

    public void ShowSheet(Sheet sheet)
    {
        _sheet?.OnClosed();
        _sheet = sheet;
        SheetHost.Content = sheet;
        if (SheetLayer.Visibility != Visibility.Visible)
        {
            SheetLayer.Visibility = Visibility.Visible;
            SheetLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }
        sheet.OnOpened();
        if (!IsVisible) ShowFromTray();
    }

    public void CloseSheet(Sheet? sheet = null)
    {
        if (_sheet == null || (sheet != null && sheet != _sheet)) return;
        var closing = _sheet;
        _sheet = null;
        SheetHost.Content = null;
        SheetLayer.Visibility = Visibility.Collapsed;
        closing.OnClosed();
    }

    void Scrim_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_sheet is { Modal: false }) CloseSheet();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _sheet is { Modal: false })
        {
            CloseSheet();
            e.Handled = true;
        }
    }
}
