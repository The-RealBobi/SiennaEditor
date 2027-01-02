using SkiaSharp;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal sealed class VictoryRoadTextEffects : IDisposable
{
    internal const int Padding = 4;
    private readonly int width, height;
    private readonly int cellHeight;
    private readonly double scaleX, scaleY;
    private readonly int rubyCellHeight;
    private readonly SKImage[] atlas;
    private readonly SKSurface mask;
    private const string OutlineShader = """
        uniform shader glyphMask;
        uniform float radius;
        uniform float3 fillColor;
        uniform float3 outlineColor;

        half4 main(float2 p)
        {
            half center = glyphMask.eval(p).a;
            half coverage = center;
            float diagonal = radius * 0.707107;
            coverage = max(coverage, glyphMask.eval(p + float2(radius, 0)).a);
            coverage = max(coverage, glyphMask.eval(p - float2(radius, 0)).a);
            coverage = max(coverage, glyphMask.eval(p + float2(0, radius)).a);
            coverage = max(coverage, glyphMask.eval(p - float2(0, radius)).a);
            coverage = max(coverage, glyphMask.eval(p + float2(diagonal, diagonal)).a);
            coverage = max(coverage, glyphMask.eval(p - float2(diagonal, diagonal)).a);
            coverage = max(coverage, glyphMask.eval(p + float2(diagonal, -diagonal)).a);
            coverage = max(coverage, glyphMask.eval(p - float2(diagonal, -diagonal)).a);
            return half4(mix(outlineColor, fillColor, center) * coverage, coverage);
        }
        """;
    private readonly SKRuntimeEffect outlineEffect;

    public VictoryRoadTextEffects(VictoryRoadFont font, SKImage[] atlas, int width, int height)
    {
        this.width = width;
        this.height = height;
        cellHeight = font.CellHeight;
        scaleX = font.HorizontalScale;
        scaleY = font.VerticalScale;
        rubyCellHeight = font.Ruby?.CellHeight ?? 0;
        this.atlas = atlas;
        outlineEffect = SKRuntimeEffect.CreateShader(OutlineShader, out string error)
            ?? throw new InvalidOperationException(error);
        mask = SKSurface.Create(new SKImageInfo(width + 2 * Padding, height + 2 * Padding));
    }

    internal void Clear() => mask.Canvas.Clear(SKColors.Transparent);

    /// <summary>Draws lines at the given scale relative to the font metrics.</summary>
    internal void DrawText(SKCanvas output, IEnumerable<(VictoryRoadLine Line, double X, double Y)> lines, double size,
        int visible, float outlineWidth, SKPoint3 fill, SKPoint3 outline)
    {
        Clear();
        double left = width, top = height, right = 0, bottom = 0;
        foreach (var (line, x, y) in lines)
        {
            DrawLine(line, x, y, scaleX * size, scaleY * size, visible);
            top = Math.Min(top, RubyTop(y, scaleY * size));
            bottom = Math.Max(bottom, y + cellHeight * scaleY * size);
            left = Math.Min(left, x);
            right = Math.Max(right, x + line.Width * scaleX * size);
        }
        if (bottom > top && right > left)
            Compose(output, outlineWidth, fill, outline, top, bottom, Math.Max(0, left - 2 * Padding), Math.Min(width, right + 2 * Padding));
    }

    internal void DrawLine(VictoryRoadLine line, double x, double y, double scaleX, double scaleY, int visible)
    {
        foreach (var (glyph, offset, order) in line.Glyphs)
        {
            if (order > visible) break;
            DrawGlyph(glyph, x + offset * scaleX, y, scaleX, scaleY, cellHeight);
        }
        foreach (var (glyph, offset, order) in line.Readings)
        {
            if (order > visible) break;
            DrawGlyph(glyph, x + offset * scaleX, RubyTop(y, scaleY), scaleX * VictoryRoadFont.RubyScale,
                scaleY * VictoryRoadFont.RubyScale, rubyCellHeight);
        }
    }

    internal const double RubyLift = 5;

    internal double RubyTop(double top, double scaleY) =>
        rubyCellHeight == 0 ? top : top - (rubyCellHeight - 10) * scaleY * VictoryRoadFont.RubyScale - RubyLift;

    private void DrawGlyph(VictoryRoadGlyph glyph, double left, double top, double scaleX, double scaleY, int height)
    {
        if (left >= width + Padding) return;
        var source = new SKRect(glyph.X, glyph.Y, glyph.X + glyph.Width, glyph.Y + height);
        var target = new SKRect((float)(left + Padding), (float)(top + Padding),
            (float)(left + Padding + glyph.Width * scaleX), (float)(top + Padding + height * scaleY));
        mask.Canvas.DrawImage(atlas[glyph.Channel], source, target, new SKSamplingOptions(SKFilterMode.Linear));
    }

    internal void Compose(SKCanvas output, float radius, SKPoint3 fill, SKPoint3 outline, double top, double bottom,
        double left = 0, double? right = null)
    {
        using var coverage = mask.Snapshot();
        using var glyphMask = coverage.ToShader(SKShaderTileMode.Decal, SKShaderTileMode.Decal,
            new SKSamplingOptions(SKFilterMode.Linear), SKMatrix.CreateTranslation(-Padding, -Padding));
        var uniforms = new SKRuntimeEffectUniforms(outlineEffect)
        {
            ["radius"] = radius,
            ["fillColor"] = fill,
            ["outlineColor"] = outline
        };
        var children = new SKRuntimeEffectChildren(outlineEffect) { ["glyphMask"] = glyphMask };
        using var shader = outlineEffect.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = shader };
        output.DrawRect((float)left, (float)top - Padding, (float)((right ?? width) - left), (float)(bottom - top + 2 * Padding), paint);
    }

    public void Dispose()
    {
        mask.Dispose();
        outlineEffect.Dispose();
    }
}
