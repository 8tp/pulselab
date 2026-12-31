using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace PulseLab.App;

/// <summary>One palette. Colour is kept for data: <c>Trace</c>, <c>Trace2</c> and <c>Bad</c>. Everything else is neutral.</summary>
internal sealed record Palette(
    string Window, string Pane, string Plot, string Line, string Grid, string Text, string Dim,
    string Control, string ControlEdge, string Trace, string Trace2, string Bad);

/// <summary>
/// Dark, light, or whatever Windows uses. XAML reads brushes through DynamicResource and charts read
/// them on every render, so replacing the palette dictionary recolours the open window.
/// </summary>
public static class ThemeManager
{
    public const string Windows = "windows";
    public const string Dark = "dark";
    public const string Light = "light";

    public static readonly IReadOnlyList<string> Choices = [Windows, Dark, Light];

    private static readonly Palette DarkPalette = new(
        "#1C1D1D", "#212222", "#161717", "#383A39", "#303231", "#D6D8D6", "#9B9E9B",
        "#2B2D2C", "#6F7370", "#8DB7D2", "#D2A15F", "#E06A55");

    private static readonly Palette LightPalette = new(
        "#DCDDD8", "#E7E8E3", "#F7F8F4", "#B4B7B0", "#C6D3C9", "#222423", "#5A5E5A",
        "#F1F2EE", "#7F837C", "#23527C", "#A05A12", "#B8311E");

    private static Dictionary<string, SolidColorBrush> _brushes = Build(DarkPalette);
    private static ResourceDictionary? _dictionary;

    /// <summary>Raised after the colours change, including when Windows switches mode.</summary>
    public static event Action? ThemeChanged;

    public static string Choice { get; private set; } = Windows;

    /// <summary>An unknown name means the default.</summary>
    public static string Normalize(string? id) => id?.ToLowerInvariant() switch
    {
        Dark => Dark,
        Light => Light,
        _ => Windows,
    };

    public static void Initialize(string? choice)
    {
        Choice = Normalize(choice);
        Load();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && Choice == Windows)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(Windows));
        };
    }

    public static void Apply(string choice)
    {
        Choice = Normalize(choice);
        Load();
        ThemeChanged?.Invoke();
    }

    public static SolidColorBrush Brush(string token) => _brushes[token];

    private static bool WindowsIsLight()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    private static void Load()
    {
        bool light = Choice == Light || (Choice == Windows && WindowsIsLight());
        _brushes = Build(light ? LightPalette : DarkPalette);
        if (Application.Current is not { } app) return;
        var dictionary = new ResourceDictionary();
        foreach (var (token, brush) in _brushes) dictionary[token + "Brush"] = brush;
        if (_dictionary != null) app.Resources.MergedDictionaries.Remove(_dictionary);
        app.Resources.MergedDictionaries.Add(_dictionary = dictionary);
    }

    private static Dictionary<string, SolidColorBrush> Build(Palette p)
    {
        Color text = Parse(p.Text), window = Parse(p.Window), pane = Parse(p.Pane), control = Parse(p.Control);
        var trace = Parse(p.Trace);
        var colors = new Dictionary<string, Color>
        {
            ["Window"] = window, ["Pane"] = pane, ["Plot"] = Parse(p.Plot), ["Line"] = Parse(p.Line), ["Grid"] = Parse(p.Grid),
            ["Text"] = text, ["Dim"] = Parse(p.Dim), ["Control"] = control, ["ControlEdge"] = Parse(p.ControlEdge),
            ["Trace"] = trace, ["Trace2"] = Parse(p.Trace2), ["Bad"] = Parse(p.Bad),
            ["TraceFill"] = Color.FromArgb(56, trace.R, trace.G, trace.B),
            ["Hover"] = Mix(control, text, .10), ["Row"] = Mix(pane, text, .07), ["Select"] = Mix(pane, text, .14), ["KeyHover"] = Mix(text, window, .16),
        };
        return colors.ToDictionary(c => c.Key, c => { var brush = new SolidColorBrush(c.Value); brush.Freeze(); return brush; });
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static Color Parse(string hex)
    {
        uint rgb = uint.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}
