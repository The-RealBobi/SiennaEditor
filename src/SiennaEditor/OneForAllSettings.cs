using System.Diagnostics;
using System.Text.Json;

namespace SiennaEditor;

/// <summary>The extraction choices that OneForAll keeps between uses.</summary>
internal sealed record OneForAllSettings(bool OnlyModified = false, DocumentExportFormat Format = DocumentExportFormat.Cfg)
{
    private static string SettingsFile => Environment.GetEnvironmentVariable("SIENNA_ONEFORALL_SETTINGS") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SiennaEditor", "oneforall.json");

    internal static OneForAllSettings Read()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return new();
            using var json = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            var root = json.RootElement;
            if (root.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return new(root.GetBoolean());
            if (root.ValueKind != JsonValueKind.Object) return new();
            bool onlyModified = root.TryGetProperty(nameof(OnlyModified), out var modified) && modified.ValueKind == JsonValueKind.True;
            var format = root.TryGetProperty(nameof(Format), out var saved) && saved.ValueKind == JsonValueKind.String &&
                Enum.TryParse(saved.GetString(), out DocumentExportFormat parsed) && Enum.IsDefined(parsed)
                ? parsed : DocumentExportFormat.Cfg;
            return new(onlyModified, format);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error);
            return new();
        }
    }

    /// <summary>Files can still be extracted when the choices cannot be saved.</summary>
    internal bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(SettingsFile))!);
            EditorWindow.AtomicWrite(SettingsFile, JsonSerializer.SerializeToUtf8Bytes(new { OnlyModified, Format = Format.ToString() }));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error);
            return false;
        }
    }
}
