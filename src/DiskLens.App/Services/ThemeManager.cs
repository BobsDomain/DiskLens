using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DiskLens.App.ViewModels;
using Microsoft.Win32;

namespace DiskLens.App.Services;

/// <summary>
/// Light / Dark / follow-Windows theming. Standard controls get WPF's Fluent theme
/// (Application.ThemeMode); DiskLens's own colours are brushes in Application.Resources that
/// are swapped here and referenced everywhere with DynamicResource.
/// </summary>
public static class ThemeManager
{
    public static AppTheme Current { get; private set; } = AppTheme.System;
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the palette changed (the chart redraws itself).</summary>
    public static event EventHandler? Changed;

    private static bool _hooked;

    private static readonly Dictionary<string, (string light, string dark)> Palette = new()
    {
        ["Accent"] = ("#2B579A", "#5B8DEF"),
        ["AccentHover"] = ("#1E4682", "#4A7BDB"),
        ["AccentLight"] = ("#DCE6F4", "#2E4A75"),
        ["Surface"] = ("#FFFFFF", "#1B1D21"),
        ["Text"] = ("#1F2933", "#E6E8EB"),
        ["Chrome"] = ("#F3F5F8", "#24272C"),
        ["Line"] = ("#D9DEE5", "#3A3F46"),
        ["Muted"] = ("#667085", "#9AA4B2"),
        ["BarBack"] = ("#E6EBF2", "#353A42"),
        ["Hover"] = ("#E3EAF5", "#313845"),
        ["Pressed"] = ("#C9D7EE", "#3B4557"),
        ["GroupAlt"] = ("#F1F5FB", "#262C35"),
        ["AltRow"] = ("#FAFBFD", "#202328"),
        ["GridLine"] = ("#EEF1F5", "#2E3238"),
        ["Grow"] = ("#C0392B", "#FF7466"),
        ["Shrink"] = ("#2E8B57", "#4CC38A"),
        ["Folder"] = ("#C9A227", "#E2B93B"),
        ["Warn"] = ("#C47F00", "#F0A630"),
    };

    public static void Apply(AppTheme theme)
    {
        Current = theme;
        IsDark = theme == AppTheme.Dark || (theme == AppTheme.System && WindowsUsesDarkMode());

        var app = Application.Current;
        if (app == null) return;

#pragma warning disable WPF0001 // Fluent ThemeMode is marked experimental
        try
        {
            app.ThemeMode = theme switch
            {
                AppTheme.Light => ThemeMode.Light,
                AppTheme.Dark => ThemeMode.Dark,
                _ => ThemeMode.System,
            };
        }
        catch
        {
            // Fluent unavailable (very old Windows): our own palette still switches.
        }
#pragma warning restore WPF0001

        foreach (var (key, (light, dark)) in Palette)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(IsDark ? dark : light));
            b.Freeze();
            app.Resources[key] = b;
        }

        foreach (Window w in app.Windows) ApplyTitleBar(w);

        if (!_hooked)
        {
            _hooked = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (Current == AppTheme.System && e.Category == UserPreferenceCategory.General)
                    app.Dispatcher.BeginInvoke(() => Apply(AppTheme.System));
            };
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static bool WindowsUsesDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    /// <summary>Dark (or light) native title bar to match.</summary>
    public static void ApplyTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero)
        {
            w.SourceInitialized -= OnSourceInitialized;
            w.SourceInitialized += OnSourceInitialized;
            return;
        }
        int on = IsDark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)   // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));         // pre-20H1 value
        }
        catch { /* not supported */ }
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window w) ApplyTitleBar(w);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ------------------------------------------------------------------ persisted settings

    private static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiskLens", "settings.json");

    private sealed class Settings
    {
        public string Theme { get; set; } = nameof(AppTheme.System);
    }

    public static AppTheme LoadSaved()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
                if (s != null && Enum.TryParse<AppTheme>(s.Theme, out var t)) return t;
            }
        }
        catch { /* corrupt settings: use default */ }
        return AppTheme.System;
    }

    public static void Save(AppTheme theme)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings { Theme = theme.ToString() }));
        }
        catch { /* settings are best effort */ }
    }
}
