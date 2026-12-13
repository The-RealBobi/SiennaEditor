namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal static class ChronicleProfile
{
    internal const string Game = "INAZUMA ELEVEN Victory Road";
    internal const string NameKey = "Ui.ChronicleModeVictoryRoad";

    internal static string FontForPath(string path)
    {
        string[] parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        int text = Array.FindLastIndex(parts, segment => segment.Equals("text", StringComparison.OrdinalIgnoreCase));
        string? language = text >= 0 && text + 2 < parts.Length ? parts[text + 1].Replace('-', '_').ToLowerInvariant() : null;
        return language switch
        {
            "ja" => "font_ja",
            "zh_hans" or "zh_cn" => "font_zh_hans",
            "zh_hant" or "zh_tw" => "font_zh_hant",
            _ => "font_def"
        };
    }
}
