using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using static SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle.ChroniclePreviewCanvas;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal static class ChronicleTextEffects
{
    internal static WriteableBitmap Render(VictoryRoadTextEffects effects, VictoryRoadFont font,
        VictoryRoadTextLayout body, VictoryRoadLine name, int visible, double textOrigin)
    {
        double scaleX = font.HorizontalScale, scaleY = font.VerticalScale;
        int cellHeight = font.CellHeight;
        var bitmap = new WriteableBitmap(new PixelSize(FrameWidth, PanelHeight), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var pixels = bitmap.Lock();
            using var output = SKSurface.Create(new SKImageInfo(FrameWidth, PanelHeight, SKColorType.Bgra8888, SKAlphaType.Premul),
                pixels.Address, pixels.RowBytes);
            var canvas = output.Canvas;
            canvas.Clear(SKColors.Transparent);

            double y = TextY;
            effects.Clear();
            foreach (var line in body.Lines)
            {
                if (y >= PanelHeight + VictoryRoadTextEffects.Padding) break;
                effects.DrawLine(line, textOrigin, y, scaleX, scaleY, visible);
                y += LineStep;
            }
            effects.Compose(canvas, 2.7f, new SKPoint3(1, 1, 1), new SKPoint3(20 / 255f, 20 / 255f, 20 / 255f),
                effects.RubyTop(TextY, scaleY), y - LineStep + cellHeight * scaleY);

            if (name.Glyphs.Count > 0)
            {
                effects.Clear();
                effects.DrawLine(name, SpeakerX, SpeakerY, scaleX * 0.8, scaleY * 0.8, int.MaxValue);
                effects.Compose(canvas, 2.7f, new SKPoint3(1, 216 / 255f, 59 / 255f), new SKPoint3(59 / 255f, 47 / 255f, 0),
                    effects.RubyTop(SpeakerY, scaleY * 0.8), SpeakerY + cellHeight * scaleY * 0.8);
            }
            canvas.Flush();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}