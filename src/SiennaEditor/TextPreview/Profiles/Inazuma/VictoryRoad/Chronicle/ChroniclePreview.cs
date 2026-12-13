using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CFGBINManager;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal sealed record ChronicleGlyph(int X, int Y, int Width, int Offset, int Advance, int Channel);

internal sealed record ChronicleLine(IReadOnlyList<(ChronicleGlyph Glyph, double X, int Order)> Glyphs,
    IReadOnlyList<(ChronicleGlyph Glyph, double X, int Order)> Readings, double Width);

internal sealed record ChronicleLayout(IReadOnlyList<ChronicleLine> Lines, IReadOnlySet<Rune> Missing, int Count);

internal sealed class ChronicleFont
{
    private static readonly Regex RubyPattern = new(@"\[([^\[\]/\r\n]+)/([^\[\]/\r\n]+)\]", RegexOptions.NonBacktracking);
    public const double RubyScale = 20d / 18;
    private readonly Dictionary<uint, ChronicleGlyph> glyphs;
    private readonly Dictionary<(uint Left, uint Right), int> kerning;

    private ChronicleFont(int cellHeight, int atlasWidth, int atlasHeight, Dictionary<uint, ChronicleGlyph> glyphs,
        Dictionary<(uint, uint), int> kerning)
    {
        CellHeight = cellHeight;
        AtlasWidth = atlasWidth;
        AtlasHeight = atlasHeight;
        this.glyphs = glyphs;
        this.kerning = kerning;
    }

    public int CellHeight { get; }

    public int AtlasWidth { get; }
    public int AtlasHeight { get; }
    public ChronicleFont? Ruby { get; private set; }
    public double HorizontalScale => Ruby is null ? ChroniclePreviewCanvas.ScaleX : 1.0;
    public double VerticalScale => Ruby is null ? ChroniclePreviewCanvas.ScaleY : 0.96;

    public static ChronicleFont Read(byte[] data, bool enableRuby = false)
    {
        var document = BinCodec.Read(data, StructureCatalog.Parse("STRUCTURE_VERSION 1;"));
        var font = ReadGroup(document, 0);
        if (enableRuby) font.Ruby = ReadGroup(document, 1);
        return font;
    }

    private static ChronicleFont ReadGroup(CfgDocument document, int group)
    {
        static int Value(CfgRow row, int i) => checked((int)row.Values[i].AsInt64());
        var info = document.FindRows("INF").Single(row => Value(row, 0) == group);
        int height = Value(info, 2);
        var glyphs = new Dictionary<uint, ChronicleGlyph>();
        foreach (var row in document.FindRows("CHR").Where(row => Value(row, 0) == group))
        {
            glyphs.Add(unchecked((uint)Value(row, 2)),
                new ChronicleGlyph(Value(row, 3), Value(row, 4), Value(row, 5), Value(row, 6), Value(row, 7), Value(row, 8)));
        }

        var kerning = document.FindRows("KERN").Where(row => Value(row, 0) == group).ToDictionary(
            row => (unchecked((uint)Value(row, 1)), unchecked((uint)Value(row, 2))), row => Value(row, 3));
        if (height <= 0 || glyphs.Count != Value(info, 4) || glyphs.Values.Any(glyph =>
                glyph.Channel is < 0 or > 3 || glyph.X < 0 || glyph.Y < 0 || glyph.Width < 1 ||
                glyph.X > Value(info, 5) - glyph.Width || glyph.Y > Value(info, 6) - height))
            throw new InvalidDataException(Translate("Ui.TheFontMapDoesNotMatchThe"));
        return new ChronicleFont(height, Value(info, 5), Value(info, 6), glyphs, kerning);
    }

    internal static bool HasJapaneseReading(string? text)
    {
        if (text is null) return false;
        foreach (Match match in RubyPattern.Matches(text))
        {
            foreach (char character in match.Groups[2].ValueSpan)
                if (character is >= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fa' or >= '\uff66' and <= '\uff9d')
                    return true;
        }

        return false;
    }

    public ChronicleLayout Layout(string input, bool reserveRubyWidth = true)
    {
        HashSet<Rune> missing = [];
        List<ChronicleLine> lines = [];
        int order = 0;
        foreach (string line in input.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\\n", "\n").Split('\n'))
        {
            List<(ChronicleGlyph Glyph, double X, int Order)> positions = [];
            List<(ChronicleGlyph Glyph, double X, int Order)> readings = [];
            double advance = 0;
            uint? previous = null;
            int start = 0;
            if (Ruby is not null)
            {
                foreach (Match match in RubyPattern.Matches(line))
                {
                    Append(line.AsSpan(start, match.Index - start), positions, missing, ref advance, ref previous, ref order);
                    double baseStart = advance;
                    int firstGlyph = positions.Count;
                    Append(match.Groups[1].ValueSpan, positions, missing, ref advance, ref previous, ref order);

                    double readAdvance = 0;
                    uint? readPrevious = null;
                    int readOrder = 0;
                    List<(ChronicleGlyph Glyph, double X, int Order)> reading = [];
                    Ruby.Append(match.Groups[2].ValueSpan, reading, missing, ref readAdvance, ref readPrevious, ref readOrder);
                    double baseWidth = advance - baseStart;
                    double readWidth = Extent(reading, readAdvance) * RubyScale;
                    double runWidth = reserveRubyWidth ? Math.Max(baseWidth, readWidth) : baseWidth;
                    double baseOffset = (runWidth - baseWidth) / 2;
                    double readStart = baseStart + (runWidth - readWidth) / 2;
                    for (int i = firstGlyph; i < positions.Count; i++)
                    {
                        var (glyph, x, at) = positions[i];
                        positions[i] = (glyph, x + baseOffset, at);
                    }
                    foreach (var (glyph, x, _) in reading)
                        readings.Add((glyph, readStart + x * RubyScale, order));
                    advance = baseStart + runWidth;
                    start = match.Index + match.Length;
                }
            }
            Append(line.AsSpan(start), positions, missing, ref advance, ref previous, ref order);
            lines.Add(new ChronicleLine(positions, readings, Extent(positions, advance)));
        }
        return new ChronicleLayout(lines, missing, order);
    }

    private void Append(ReadOnlySpan<char> text, List<(ChronicleGlyph Glyph, double X, int Order)> positions,
        HashSet<Rune> missing, ref double advance, ref uint? previous, ref int order)
    {
        Span<byte> bytes = stackalloc byte[4];
        foreach (Rune rune in text.EnumerateRunes())
        {
            order++;
            bytes.Clear();
            int count = rune.EncodeToUtf8(bytes);
            uint key = BinaryPrimitives.ReadUInt32BigEndian(bytes) >> (8 * (4 - count));
            if (!glyphs.TryGetValue(key, out var glyph))
            {
                missing.Add(rune);
                previous = null;
                continue;
            }

            if (previous is uint left)
                advance += kerning.GetValueOrDefault((left, key));
            positions.Add((glyph, advance + glyph.Offset, order));
            advance += glyph.Advance;
            previous = key;
        }
    }

    private static double Extent(List<(ChronicleGlyph Glyph, double X, int Order)> positions, double advance)
    {
        foreach (var (glyph, x, _) in positions)
            advance = Math.Max(advance, x + glyph.Width);
        return advance;
    }

}

internal sealed class ChroniclePreviewCanvas : Control
{
    public const int FrameWidth = 1920;
    public const int PanelHeight = 384;

    public const double TextY = 123;
    public const double ScaleX = 0.79872;
    public const double ScaleY = 0.7488;
    public const double LineStep = 74.88;
    public const double SpeakerX = 529;
    public const double SpeakerY = 46;
    private WriteableBitmap? textLayer;
    private ChronicleLayout? revealLayout;
    private double revealOrigin;
    private double revealScale;
    private int revealUnits;

    public void ShowReveal(ChronicleLayout layout, double origin, double widthScale, int units)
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

    internal static double WidthRate(ChronicleLayout layout, double scaleX = ScaleX)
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

    private void DrawRevealed(DrawingContext context, Bitmap bitmap, Rect destination, ChronicleLayout layout)
    {
        double zoom = destination.Width / FrameWidth;
        // The name is above the first dialogue row, including its reading.
        DrawRegion(0, 0, FrameWidth, TextY - 25);
        double y = TextY;
        bool hasRuby = revealScale != ScaleX;
        const double readingLead = 18 + ChronicleTextEffects.RubyLift;
        foreach (var line in layout.Lines)
        {
            if (y - readingLead >= PanelHeight) break;
            double rubyEdge = RevealEdge(line.Readings, ChronicleFont.RubyScale);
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

    private double RevealEdge(IReadOnlyList<(ChronicleGlyph Glyph, double X, int Order)> glyphs, double glyphScale)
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
