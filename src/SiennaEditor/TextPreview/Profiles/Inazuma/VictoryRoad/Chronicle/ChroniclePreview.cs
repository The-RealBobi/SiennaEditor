using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal sealed class ChroniclePreviewCanvas : Control
{
    public const int FrameWidth = 1920;
    public const int PanelHeight = 384;

    public const double TextY = 123;
    public const double ScaleX = VictoryRoadFont.DefaultScaleX;
    public const double ScaleY = VictoryRoadFont.DefaultScaleY;
    public const double LineStep = 74.88;
    public const double SpeakerX = 529;
    public const double SpeakerY = 46;
    private WriteableBitmap? textLayer;
    private VictoryRoadTextLayout? revealLayout;
    private double revealOrigin;
    private double revealScale;
    private int revealUnits;

    public void ShowReveal(VictoryRoadTextLayout layout, double origin, double widthScale, int units)
    {
        revealLayout = layout;
        revealOrigin = origin;
        revealScale = widthScale;
        revealUnits = units;
        InvalidateVisual();
    }

    private ChronicleBackdropView? background;
    private double backgroundSeconds;
    private Bitmap? cursor;
    private Rect? cursorBounds;

    public void ShowCursor(Bitmap? next)
    {
        cursor?.Dispose();
        cursor = next;
        cursorBounds = null;
        InvalidateVisual();
    }

    public void SetCursorBounds(Rect? next)
    {
        cursorBounds = next;
        InvalidateVisual();
    }

    internal static double WidthRate(VictoryRoadTextLayout layout, double scaleX = ScaleX)
    {
        const double minimumTextWidth = 568;
        const double maximumTextWidth = 1728;
        double width = layout.Lines.Max(line => line.Width) * scaleX;
        return Math.Clamp((width - minimumTextWidth) / (maximumTextWidth - minimumTextWidth), 0, 1);
    }

    internal static double TextOrigin(double widthRate) => 676 - 580 * widthRate;

    internal static Rect ConfirmationBounds(int lines, double widthRate)
    {
        const double minimumTextHeight = 128;
        const double maximumTextHeight = 322;
        const double bodyStyleHeight = 40;
        const double frameHeight = 1080;
        const double cursorSize = 52;
        double height = bodyStyleHeight + (lines - 1) * LineStep;
        double heightRate = Math.Clamp((height - minimumTextHeight) / (maximumTextHeight - minimumTextHeight), 0, 1);
        double x = 1270 + 580 * widthRate;
        double y = 941 + 83 * heightRate - (frameHeight - PanelHeight);
        return new Rect(x - cursorSize / 2, y - cursorSize / 2, cursorSize, cursorSize);
    }

    public void ShowBackground(ChronicleBackdropView? next)
    {
        background?.Dispose();
        background = next;
        backgroundSeconds = 0;
        InvalidateVisual();
    }

    public void SetBackgroundTime(double seconds)
    {
        backgroundSeconds = seconds;
        InvalidateVisual();
    }

    public void ShowText(WriteableBitmap? next)
    {
        textLayer?.Dispose();
        textLayer = next;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 960;
        return new Size(width, width * PanelHeight / FrameWidth);
    }

    public override void Render(DrawingContext context)
    {
        var destination = new Rect(Bounds.Size);
        background?.Render(context, destination, backgroundSeconds);
        if (textLayer is not null)
        {
            if (revealLayout is { } layout && revealUnits < layout.Count)
                DrawRevealed(context, textLayer, destination, layout);
            else
                context.DrawImage(textLayer, new Rect(textLayer.Size), destination);
        }
        if (cursor is not null && cursorBounds is { } icon)
        {
            double zoom = destination.Width / FrameWidth;
            using var clip = context.PushClip(destination);
            using var transform = context.PushTransform(Matrix.CreateScale(zoom, zoom));
            context.DrawImage(cursor, new Rect(cursor.Size), icon);
        }
    }

    private void DrawRevealed(DrawingContext context, Bitmap bitmap, Rect destination, VictoryRoadTextLayout layout)
    {
        double zoom = destination.Width / FrameWidth;
        // The name is above the first dialogue row, including its reading.
        DrawRegion(0, 0, FrameWidth, TextY - 25);
        double y = TextY;
        bool hasRuby = revealScale != ScaleX;
        const double readingLead = 18 + VictoryRoadTextEffects.RubyLift;
        foreach (var line in layout.Lines)
        {
            if (y - readingLead >= PanelHeight) break;
            double rubyEdge = RevealEdge(line.Readings, VictoryRoadFont.RubyScale);
            double textEdge = RevealEdge(line.Glyphs, 1);
            double split = hasRuby ? y + 6 : y;
            DrawRegion(0, y - readingLead, rubyEdge, split);
            DrawRegion(0, split, textEdge, y + LineStep - (hasRuby ? readingLead : 0));
            y += LineStep;
        }

        void DrawRegion(double left, double top, double right, double bottom)
        {
            if (right <= left || top >= PanelHeight) return;
            Rect source = new(left, top, Math.Min(right, FrameWidth) - left, Math.Min(bottom, PanelHeight) - top);
            if (source.Width <= 0 || source.Height <= 0) return;
            Rect target = new(source.X * zoom, source.Y * zoom, source.Width * zoom, source.Height * zoom);
            context.DrawImage(bitmap, source, target);
        }
    }

    private double RevealEdge(IReadOnlyList<(VictoryRoadGlyph Glyph, double X, int Order)> glyphs, double glyphScale)
    {
        double right = 0;
        foreach (var (glyph, x, order) in glyphs)
        {
            if (order > revealUnits)
                return right == 0 ? 0 : Math.Min(right, revealOrigin + x * revealScale + 1);
            right = Math.Max(right, revealOrigin + (x + glyph.Width * glyphScale) * revealScale + 3);
        }
        return right;
    }
}