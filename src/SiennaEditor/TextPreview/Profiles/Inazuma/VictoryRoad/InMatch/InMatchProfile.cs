using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

/// <summary>
/// Measurements of the dialogue windows shown during a match (win01_15 for the player's team and
/// win01_16 for the rival), in pixels of the 1920 x 1080 screen.
/// </summary>
internal static class InMatchProfile
{
    internal const string NameKey = "Ui.InMatchDialogueVictoryRoad";

    // Each window belongs to one half of the screen.
    internal const int FrameWidth = 960;
    internal const int FrameHeight = 270;
    internal const int FrameTop = 110;

    internal const double TextWidth = 612;
    internal const double TextHeight = 160;
    internal const double TextLeft = 174;
    internal const double TextCenterY = 282;
    internal const double LineStep = 47.04;
    internal const int MaximumLines = 3;
    internal const double BodySize = 28d / 40;

    internal const double NameWidth = 426;
    internal const double NameLeft = 204;
    internal const double NameCenterY = 188;
    internal const double NameSize = 26d / 40;

    internal const int PortraitSize = 228;

    internal static double Width(VictoryRoadLine line, VictoryRoadFont font, double size) =>
        line.Width * font.HorizontalScale * size;
}
