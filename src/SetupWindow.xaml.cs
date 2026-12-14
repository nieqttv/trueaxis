using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TrueAxis.Core;
using TrueAxis.Engine;

namespace TrueAxis;

/// <summary>Setup and removal for the Windows install. Always dark, whatever the system theme.</summary>
public partial class SetupWindow : Window
{
    readonly bool _uninstall;
    bool _done;

    public SetupWindow(bool uninstall)
    {
        _uninstall = uninstall;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetDwm(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, Native.DWMWCP_ROUND);
            Native.SetDwm(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
            Grain.SetDpi(VisualTreeHelper.GetDpi(this).DpiScaleX);
            Grain.Refresh();
        };
        PathText.Text = Install.Dir;
        if (uninstall) ShowUninstall();
        else ShowInstall();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Install.FinishUninstall();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Grain.SetDpi(newDpi.DpiScaleX);
    }

    void ShowInstall()
    {
        var current = Backend.CurrentVersion;
        var installed = Install.Installed;
        VersionText.Text = "Version " + current;
        // The 4.x build kept its Python runtime next to the exe
        var legacy = Directory.Exists(Path.Combine(Install.Dir, "_internal"));
        if (installed == null)
        {
            Heading.Text = "Install TrueAxis";
            Body.Text = "TrueAxis installs for your account and adds a Start menu shortcut.";
            PrimaryButton.Content = "Install";
        }
        else
        {
            var same = !legacy && installed.ToString(3) == current;
            Heading.Text = same ? "Reinstall TrueAxis" : "Update TrueAxis";
            Body.Text = same
                ? $"TrueAxis {current} is already installed. Reinstalling keeps your settings, mappings and macros."
                : legacy
                    ? "Your current TrueAxis is replaced by the new native version. Settings, mappings and macros stay as they are."
                    : $"TrueAxis {installed.ToString(3)} is installed. Updating keeps your settings, mappings and macros.";
            PrimaryButton.Content = same ? "Reinstall" : "Update";
        }
        Option.Content = "Desktop shortcut";
        Option.IsChecked = installed == null || Install.HasDesktopShortcut;
        if (!HidHideSetup.Installed)
        {
            Height = 428;
            WheelOptions.Visibility = Visibility.Visible;
            HideWheel.Content = "Install HidHide and enable wheel hiding";
            WheelHelp.Text = "Hide the selected USB wheel from other apps during emulation. The virtual controller stays visible. Requires admin approval and a restart.";
        }
    }

    void ShowUninstall()
    {
        Heading.Text = "Remove TrueAxis";
        VersionText.Text = "Version " + Backend.CurrentVersion;
        Body.Text = "This removes TrueAxis, shortcuts and startup settings, and undoes wheel hiding set by TrueAxis. Drivers stay installed.";
        Option.Content = "Also remove settings and macros";
        Option.IsChecked = false;
        PrimaryButton.Content = "Remove";
    }

    async void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_done)
        {
            if (!_uninstall) Install.Launch();
            Close();
            return;
        }

        HideWheel.IsEnabled = false;
        PrimaryButton.IsEnabled = SecondaryButton.IsEnabled = CloseButton.IsEnabled = Option.IsEnabled = false;
        try
        {
            if (_uninstall)
            {
                var removeData = Option.IsChecked == true;
                await Task.Run(() => Install.Uninstall(removeData));
                Finish("TrueAxis is removed", "Thanks for using TrueAxis.", "Close");
                return;
            }

            Fade(Bar, 1);
            var desktop = Option.IsChecked == true;
            void Report(double f) => Dispatcher.BeginInvoke(new Action(() => BarFill.Width = Bar.ActualWidth * f));
            await Task.Run(() => Install.Run(Install.Dir, desktop, keepDesktop: false, Report));
            BarFill.Width = Bar.ActualWidth;
            var message = "Find it in the Start menu. It updates itself, and you can remove it from Settings, Apps.";
            if (HideWheel.IsChecked == true)
            {
                Heading.Text = "Setting up HidHide";
                Body.Text = "Downloading and verifying the driver. Approve the Windows prompt to install it.";
                WheelOptions.Visibility = Visibility.Collapsed;
                message = await Task.Run(HidHideSetup.Run);
            }
            Finish("TrueAxis is ready", message, "Open TrueAxis");
        }
        catch (Exception ex)
        {
            HideWheel.IsEnabled = true;
            Heading.Text = "Something went wrong";
            Body.Text = ex.Message;
            Fade(Bar, 0);
            PrimaryButton.Content = "Try again";
            PrimaryButton.IsEnabled = SecondaryButton.IsEnabled = CloseButton.IsEnabled = Option.IsEnabled = true;
        }
    }

    void Finish(string heading, string body, string button)
    {
        _done = true;
        Heading.Text = heading;
        Body.Text = body;
        WheelOptions.Visibility = Visibility.Collapsed;
        Fade(Option, 0);
        Option.IsHitTestVisible = false;
        Fade(Bar, 0);
        SecondaryButton.Visibility = Visibility.Collapsed;
        PrimaryButton.Content = button;
        PrimaryButton.IsEnabled = CloseButton.IsEnabled = true;
        PrimaryButton.Focus();
    }

    static void Fade(UIElement el, double to) =>
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase() });

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
