using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace WoWCrucible.Desktop;

/// <summary>
/// The one visual style of the app: semantic colours shared by every view, and the type scale. The brushes are single
/// shared instances whose colours change with the theme, so switching between dark and light repaints every view
/// without rebuilding it. Views use these names, never colour literals.
/// </summary>
internal static class UiTheme
{
    // Surfaces, from the deepest to the most raised.
    public static readonly SolidColorBrush Sunken = new();
    public static readonly SolidColorBrush Window = new();
    public static readonly SolidColorBrush Surface = new();
    public static readonly SolidColorBrush Raised = new();
    public static readonly SolidColorBrush Hover = new();
    public static readonly SolidColorBrush Selected = new();
    public static readonly SolidColorBrush Border = new();
    public static readonly SolidColorBrush BorderStrong = new();
    // Text.
    public static readonly SolidColorBrush Text = new();
    public static readonly SolidColorBrush TextMuted = new();
    public static readonly SolidColorBrush TextFaint = new();
    // Meaning.
    public static readonly SolidColorBrush Accent = new();
    public static readonly SolidColorBrush AccentText = new();
    public static readonly SolidColorBrush AccentSoft = new();
    public static readonly SolidColorBrush Success = new();
    public static readonly SolidColorBrush Warning = new();
    public static readonly SolidColorBrush Danger = new();
    public static readonly SolidColorBrush Info = new();
    public static readonly SolidColorBrush Scrim = new();

    // Type scale. Nothing in the app is smaller than Caption.
    public const double FontCaption = 12;
    public const double FontSmall = 13;
    public const double FontBody = 14;
    public const double FontSubtitle = 16;
    public const double FontTitle = 20;
    public const double FontHero = 26;

    public const double DefaultScale = 1.1;
    public static readonly double[] Scales = [0.9, 1.0, 1.1, 1.25, 1.4, 1.6];

    public static bool IsDark { get; private set; } = true;

    static UiTheme() => Apply(true);

    private static readonly (SolidColorBrush Brush, string Name, string Dark, string Light)[] Palette =
    [
        (Sunken, "Sunken", "#080B10", "#E6EAF0"),
        (Window, "Window", "#0D1117", "#F3F5F9"),
        (Surface, "Surface", "#131923", "#FFFFFF"),
        (Raised, "Raised", "#1B2230", "#EDF0F5"),
        (Hover, "Hover", "#253046", "#E1E7F0"),
        (Selected, "Selected", "#24324A", "#D9E4F6"),
        (Border, "Border", "#2B3445", "#CDD5E1"),
        (BorderStrong, "BorderStrong", "#3E4B63", "#A9B5C7"),
        (Text, "Text", "#E8EBF2", "#1A2030"),
        (TextMuted, "TextMuted", "#A7B1C2", "#4A5568"),
        (TextFaint, "TextFaint", "#808CA1", "#6B778A"),
        (Accent, "Accent", "#D59A3A", "#A0660C"),
        (AccentText, "AccentText", "#0D1117", "#FFFFFF"),
        (AccentSoft, "AccentSoft", "#3A2D16", "#F5E6C9"),
        (Success, "Success", "#6CC98C", "#237A43"),
        (Warning, "Warning", "#E7BA5E", "#94650A"),
        (Danger, "Danger", "#E8706D", "#B93434"),
        (Info, "Info", "#6CC6E4", "#1C759A"),
        (Scrim, "Scrim", "#C0050709", "#80202838")
    ];

    public static void Apply(bool dark)
    {
        IsDark = dark;
        foreach (var (brush, _, darkColor, lightColor) in Palette) brush.Color = Color.Parse(dark ? darkColor : lightColor);
        if (Application.Current is { } app) app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    /// <summary>Makes the brushes available to XAML as {StaticResource Ui.Name}.</summary>
    public static void Register(IResourceDictionary resources)
    {
        foreach (var (brush, name, _, _) in Palette) resources["Ui." + name] = brush;
    }

    /// <summary>"System", "Dark" or "Light" as saved in settings; System follows Windows.</summary>
    public static bool ResolveDark(string? setting) => setting switch
    {
        "Light" => false,
        "Dark" => true,
        _ => Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant != Avalonia.Platform.PlatformThemeVariant.Light
    };

    private static readonly Dictionary<string, SolidColorBrush> Picked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The theme brush for a colour chosen at runtime by older views (a state colour picked by a condition). Greys map
    /// to surfaces or text by lightness; colours map to accent, success, warning, danger or info by hue.
    /// </summary>
    public static SolidColorBrush Pick(string hex)
    {
        if (Picked.TryGetValue(hex, out var known)) return known;
        var color = Color.Parse(hex);
        var hsl = color.ToHsl();
        var (hue, saturation, lightness) = (hsl.H, hsl.S, hsl.L);
        SolidColorBrush brush;
        if (saturation < 0.25 || lightness < 0.12)
            brush = lightness switch
            {
                < 0.055 => Sunken, < 0.085 => Window, < 0.125 => Surface, < 0.175 => Raised, < 0.215 => Hover,
                < 0.30 => Border, < 0.42 => BorderStrong, < 0.58 => TextFaint, < 0.80 => TextMuted, _ => Text
            };
        else if (hue is >= 20 and < 40) brush = lightness < 0.35 ? AccentSoft : Accent;
        else if (hue is >= 40 and < 70) brush = lightness < 0.35 ? AccentSoft : Warning;
        else if (hue is < 20 or >= 330) brush = lightness < 0.3 ? Raised : Danger;
        else if (hue is >= 70 and < 170) brush = lightness < 0.25 ? Raised : Success;
        else if (hue is >= 170 and < 265) brush = lightness < 0.32 ? Selected : Info;
        else brush = lightness < 0.4 ? Raised : TextMuted;
        Picked[hex] = brush;
        return brush;
    }

    public static double ValidScale(double scale) => double.IsFinite(scale) && scale is >= 0.75 and <= 2 ? scale : DefaultScale;
}
