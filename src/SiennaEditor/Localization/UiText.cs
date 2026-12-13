global using static SiennaEditor.UiText;

using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;

namespace SiennaEditor;

internal static class UiText
{
    internal sealed record Language(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    internal static IReadOnlyList<Language> Languages { get; } =
        [new("en", "English"), new("es-ES", "Español (España)")];

    private static readonly Dictionary<string, string> English = ReadCatalog("en");
    private static Dictionary<string, string> current = English;
    private static ResourceDictionary? resources;
    private static string PreferencePath => Environment.GetEnvironmentVariable("SIENNA_LANGUAGE_SETTINGS") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SiennaEditor", "language.json");

    internal static Language CurrentLanguage { get; private set; } = Languages[0];

    internal static void Initialize()
    {
        string? preference = null;
        try
        {
            if (File.Exists(PreferencePath))
                preference = JsonSerializer.Deserialize<string>(File.ReadAllText(PreferencePath));
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }

        string systemLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Apply(Languages.FirstOrDefault(language => language.Code == preference)
            ?? Languages.FirstOrDefault(language => CultureInfo.GetCultureInfo(language.Code).TwoLetterISOLanguageName == systemLanguage)
            ?? Languages[0]);
    }

    internal static void Change(Language language)
    {
        if (language == CurrentLanguage) return;
        string path = PreferencePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(language.Code));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }

        Apply(language);
    }

    internal static void InstallResources(Application app)
    {
        var next = new ResourceDictionary();
        foreach (var (key, value) in English)
            next[key] = current.GetValueOrDefault(key, value);
        var dictionaries = app.Resources.MergedDictionaries;
        if (resources is not null) dictionaries.Remove(resources);
        resources = next;
        dictionaries.Add(next);
    }

    private static void Apply(Language language)
    {
        current = language.Code == "en" ? English : ReadCatalog(language.Code);
        CurrentLanguage = language;
        var culture = CultureInfo.GetCultureInfo(language.Code);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        if (Application.Current is { } app) InstallResources(app);
    }

    internal static string Translate(string key) => current.GetValueOrDefault(key) ?? English.GetValueOrDefault(key) ?? key;

    internal static string Translate(string key, params object?[] values) =>
        string.Format(CultureInfo.CurrentUICulture, Translate(key), values);

    internal static IDisposable BindText(AvaloniaObject control, AvaloniaProperty property, string key) =>
        control.Bind(property, Application.Current!.GetResourceObservable(key));

    internal static void BindText(AvaloniaObject control, AvaloniaProperty property, string key, string argument) =>
        control.Bind(property, Application.Current!.GetResourceObservable(key,
            value => value is string format ? string.Format(CultureInfo.CurrentUICulture, format, argument) : ""));

    private static Dictionary<string, string> ReadCatalog(string code)
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("SiennaEditor.Localization." + code + ".json")
            ?? throw new InvalidDataException($"Missing application language catalog '{code}'.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException($"Invalid application language catalog '{code}'.");
    }
}
