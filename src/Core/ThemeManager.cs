using System;
using System.Windows;
using Microsoft.Win32;

namespace TrueAxis.Core;

/// <summary>Light and dark from Taelo. A saved choice wins; with none, TrueAxis follows Windows.</summary>
public static class ThemeManager
{
    static readonly Uri LightUri = new("pack://application:,,,/TrueAxis;component/Themes/Light.xaml");
    static readonly Uri DarkUri = new("pack://application:,,,/TrueAxis;component/Themes/Dark.xaml");

    public static bool IsDark { get; private set; }
    public static event Action? Changed;
    static string _mode = "";

    public static void Init(string mode)
    {
        _mode = mode;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && _mode.Length == 0)
                Application.Current.Dispatcher.BeginInvoke(new Action(Apply));
        };
        Apply();
    }

    public static void Set(string mode)
    {
        _mode = mode;
        Apply();
    }

    static void Apply()
    {
        var dark = _mode == "dark" || (_mode.Length == 0 && SystemIsDark());
        var dicts = Application.Current.Resources.MergedDictionaries;
        var source = dark ? DarkUri : LightUri;
        if (dicts.Count == 0) dicts.Add(new ResourceDictionary { Source = source });
        else if (dicts[0].Source != source) dicts[0] = new ResourceDictionary { Source = source };
        IsDark = dark;
        Grain.Refresh();
        Changed?.Invoke();
    }

    static bool SystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }
}
