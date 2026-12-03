using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CryoFile.Services;

public enum AppTheme
{
    Light,
    Dark
}

/// <summary>
/// Manages Light and Dark theme ResourceDictionaries and Windows title bar appearance.
/// </summary>
public sealed class ThemeService
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    public AppTheme CurrentTheme { get; private set; } = AppTheme.Light;

    /// <summary>
    /// Applies the requested theme dictionary to the application and updates the window title bar.
    /// </summary>
    public void ApplyTheme(AppTheme theme, Window? targetWindow = null)
    {
        CurrentTheme = theme;

        string uriString = theme == AppTheme.Dark
            ? "pack://application:,,,/CryoFile;component/Themes/DarkTheme.xaml"
            : "pack://application:,,,/CryoFile;component/Themes/LightTheme.xaml";

        var dictionary = new ResourceDictionary
        {
            Source = new Uri(uriString, UriKind.Absolute)
        };

        ResourceDictionary appResources = Application.Current.Resources;
        appResources.MergedDictionaries.Clear();
        appResources.MergedDictionaries.Add(dictionary);

        if (targetWindow is not null)
        {
            ApplyWindowTitleBarTheme(targetWindow, theme == AppTheme.Dark);
        }
    }

    /// <summary>
    /// Toggles between Light and Dark themes.
    /// </summary>
    public AppTheme ToggleTheme(Window? targetWindow = null)
    {
        AppTheme next = CurrentTheme == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
        ApplyTheme(next, targetWindow);
        return next;
    }

    /// <summary>
    /// Updates the native Windows title bar to match the active theme when the window handle exists.
    /// </summary>
    public static void ApplyWindowTitleBarTheme(Window window, bool useDarkMode)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int enabled = useDarkMode ? 1 : 0;
        int hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
        if (hr != 0)
        {
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attr,
        ref int attrValue,
        int attrSize);
}
