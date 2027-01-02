namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal static class VictoryRoadTypewriter
{
    private const double SecondsPerUnit = 0.008;

    internal static int VisibleAtFrame(double seconds, int fps, int total)
    {
        double frame = Math.Floor(seconds * fps);
        return (int)Math.Min(total, Math.Floor(frame / (fps * SecondsPerUnit)));
    }
}
