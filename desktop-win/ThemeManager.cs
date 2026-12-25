using System.IO;
using System.Windows;
using System.Windows.Interop;
using Newtonsoft.Json;

namespace WorkflowBoard;

internal enum ThemeKind
{
    Light,
    Dark,
}

/// <summary>
/// Swaps Light / DarkGlass dictionaries at runtime and persists the choice.
/// Missing or corrupt ui-settings.json falls back to Light.
/// </summary>
internal static class ThemeManager
{
    const string LightSource = "Themes/Light.xaml";
    const string DarkSource = "Themes/DarkGlass.xaml";
    const string ControlsSource = "Themes/Controls.xaml";

    static readonly JsonSerializerSettings JsonOptions = new() { Formatting = Formatting.Indented };

    public static ThemeKind Current { get; private set; } = ThemeKind.Light;
    public static bool IsDark => Current == ThemeKind.Dark;
    public static event Action? Changed;

    public static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WorkflowBoard", "ui-settings.json");

    public static void Initialize()
    {
        Current = Load();
        Apply();
    }

    public static void Toggle() => Set(IsDark ? ThemeKind.Light : ThemeKind.Dark);

    public static void Set(ThemeKind kind)
    {
        if (Current == kind && Application.Current?.Resources.MergedDictionaries.Count >= 2)
        {
            ApplyChromeToOpenWindows();
            return;
        }
        Current = kind;
        Apply();
        Save();
        Changed?.Invoke();
    }

    public static void ApplyChrome(IntPtr hwnd) => NativeMethods.ApplyChrome(hwnd, IsDark);

    public static void ApplyChromeToOpenWindows()
    {
        if (Application.Current is null) return;
        foreach (Window window in Application.Current.Windows)
        {
            if (window is null) continue;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
                NativeMethods.ApplyChrome(hwnd, IsDark);
        }
    }

    static void Apply()
    {
        var app = Application.Current;
        if (app is null) return;
        var dicts = app.Resources.MergedDictionaries;
        EnsureDictionary(dicts, 0, ControlsSource);
        EnsureDictionary(dicts, 1, IsDark ? DarkSource : LightSource);
        ApplyChromeToOpenWindows();
    }

    static void EnsureDictionary(System.Collections.ObjectModel.Collection<ResourceDictionary> dicts, int index, string source)
    {
        var uri = new Uri(source, UriKind.Relative);
        if (dicts.Count > index)
        {
            var current = dicts[index].Source?.OriginalString ?? "";
            if (string.Equals(current, source, StringComparison.OrdinalIgnoreCase)
                || current.EndsWith(source, StringComparison.OrdinalIgnoreCase))
                return;
            dicts[index] = new ResourceDictionary { Source = uri };
            return;
        }
        while (dicts.Count < index)
            dicts.Add(new ResourceDictionary { Source = new Uri(ControlsSource, UriKind.Relative) });
        dicts.Add(new ResourceDictionary { Source = uri });
    }

    static ThemeKind Load()
    {
        try
        {
            var path = SettingsPath;
            if (!File.Exists(path)) return ThemeKind.Light;
            var json = File.ReadAllText(path);
            var root = Newtonsoft.Json.Linq.JObject.Parse(json);
            var theme = root.GetValue("theme", StringComparison.OrdinalIgnoreCase)
                ?? root.GetValue("Theme", StringComparison.OrdinalIgnoreCase);
            if (theme != null)
            {
                var value = theme.Type == Newtonsoft.Json.Linq.JTokenType.String
                    ? theme.ToObject<string>()
                    : theme.ToString();
                if (string.Equals(value, "Dark", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "DarkGlass", StringComparison.OrdinalIgnoreCase))
                    return ThemeKind.Dark;
            }
        }
        catch
        {
            // Corrupt or unreadable settings fall back to Light.
        }
        return ThemeKind.Light;
    }

    static void Save()
    {
        try
        {
            var path = SettingsPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var payload = JsonConvert.SerializeObject(new UiSettings { Theme = Current == ThemeKind.Dark ? "Dark" : "Light" }, JsonOptions);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, payload);
            File.Copy(tmp, path, overwrite: true);
            File.Delete(tmp);
        }
        catch
        {
            // Persistence is best-effort; the in-memory theme still applies.
        }
    }

    sealed class UiSettings
    {
        public string Theme { get; set; } = "Light";
    }
}
