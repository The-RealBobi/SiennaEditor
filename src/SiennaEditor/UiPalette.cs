using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace SiennaEditor;

internal static class UiPalette
{
    internal const string DefaultSeed = "#69B8AE";
    internal static string? Seed { get; private set; }
    private static string PreferenceFile => Environment.GetEnvironmentVariable("SIENNA_THEME_SETTINGS") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SiennaEditor", "theme.json");

    internal static void Initialize(Application app)
    {
        try
        {
            if (File.Exists(PreferenceFile) && TryParse(JsonSerializer.Deserialize<string>(File.ReadAllText(PreferenceFile)), out Color saved))
                Seed = Format(saved);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error);
        }

        Apply(app, Seed is null ? null : Color.Parse(Seed));
    }

    internal static bool TryParse(string? value, out Color color)
    {
        color = default;
        string? text = value?.Trim();
        return text is { Length: 7 } && text[0] == '#' && Color.TryParse(text, out color);
    }

    private static string Format(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal static void Save(Color? color)
    {
        string? seed = color is { } selected ? Format(selected) : null;
        if (seed == Seed) return;
        Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile)!);
        EditorWindow.AtomicWrite(PreferenceFile, JsonSerializer.SerializeToUtf8Bytes(seed));
        Seed = seed;
        Apply(Application.Current!, color);
    }

    internal static void BindWindow(Window window)
    {
        var app = Application.Current!;
        window.Bind(Window.BackgroundProperty, app.GetResourceObservable("CanvasBrush"));
        window.Bind(Window.ForegroundProperty, app.GetResourceObservable("TextBrush"));
    }

    internal static void Apply(Application app, Color? color)
    {
        bool light = color is { } luminanceSeed && Luminance(luminanceSeed) > .72;
        app.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        var palette = Build(color);
        foreach (var (key, value) in palette)
        {
            if (key == "SystemAccentColor") app.Resources[key] = value;
            else app.Resources[key] = new SolidColorBrush(value);
        }
    }

    internal static IReadOnlyDictionary<string, Color> Build(Color? color)
    {
        if (color is not { } seed)
        {
            return new Dictionary<string, Color>
            {
                ["CanvasBrush"] = Color.Parse("#191D22"), ["PanelBrush"] = Color.Parse("#242A32"),
                ["ActionBrush"] = Color.Parse("#35434C"), ["ValueBrush"] = Color.Parse("#20262D"),
                ["SelectedBrush"] = Color.Parse("#2C5552"), ["LineBrush"] = Color.Parse("#39414B"),
                ["TextBrush"] = Color.Parse("#E3E8ED"), ["MutedBrush"] = Color.Parse("#A4AFBB"),
                ["SearchMatchBrush"] = Color.Parse("#E7C55B"), ["AdditionBrush"] = Color.Parse("#75C998"),
                ["DropBrush"] = Color.Parse(DefaultSeed), ["SystemAccentColor"] = Color.Parse("#0078D7")
            };
        }

        bool light = Luminance(seed) > .72;
        Color foreground = Color.Parse(light ? "#131216" : "#FAF9FC");
        Color neutral = Color.Parse(light ? "#FAF9FC" : "#131216");
        Color canvas = Blend(neutral, seed, .06);
        Color panel = Blend(canvas, foreground, .05);
        Color value = Blend(canvas, foreground, .035);
        Color action = Blend(canvas, seed, .18);
        Color selection = Blend(canvas, seed, .27);
        Color accent = Against(seed, foreground, 4.5, panel, value, action, selection);

        return new Dictionary<string, Color>
        {
            ["CanvasBrush"] = canvas, ["PanelBrush"] = panel,
            ["ActionBrush"] = action, ["ValueBrush"] = value,
            ["SelectedBrush"] = selection, ["LineBrush"] = Against(Blend(canvas, foreground, .25), foreground, 3, canvas, value),
            ["TextBrush"] = foreground, ["MutedBrush"] = Against(Blend(foreground, canvas, .25), foreground, 4.5, panel, value, selection),
            ["SearchMatchBrush"] = Against(Color.Parse(light ? "#825500" : "#E7C55B"), foreground, 4.5, value, selection),
            ["AdditionBrush"] = Against(Color.Parse(light ? "#21683E" : "#75C998"), foreground, 4.5, panel, selection),
            ["DropBrush"] = accent, ["SystemAccentColor"] = accent
        };
    }

    private static Color Against(Color color, Color foreground, double minimum, params Color[] surfaces)
    {
        while (color != foreground && surfaces.Any(surface => Contrast(color, surface) < minimum))
        {
            Color next = Blend(color, foreground, .2);
            color = next == color ? foreground : next;
        }
        return color;
    }

    private static double Contrast(Color left, Color right)
    {
        double a = Luminance(left), b = Luminance(right);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);

    private static double Linear(byte value)
    {
        double channel = value / 255d;
        return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
    }

    private static Color Blend(Color from, Color to, double weight) =>
        Color.FromRgb(Channel(from.R, to.R, weight), Channel(from.G, to.G, weight), Channel(from.B, to.B, weight));

    private static byte Channel(byte from, byte to, double weight) =>
        (byte)Math.Round(from + (to - from) * weight);
}
