using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using CFGBINManager;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal sealed record VictoryRoadGlyph(int X, int Y, int Width, int Offset, int Advance, int Channel);

internal sealed record VictoryRoadLine(IReadOnlyList<(VictoryRoadGlyph Glyph, double X, int Order)> Glyphs,
    IReadOnlyList<(VictoryRoadGlyph Glyph, double X, int Order)> Readings, double Width);

internal sealed record VictoryRoadTextLayout(IReadOnlyList<VictoryRoadLine> Lines, IReadOnlySet<Rune> Missing, int Count);

internal sealed class VictoryRoadFont
{
    private static readonly Regex RubyPattern = new(@"\[([^\[\]/\r\n]+)/([^\[\]/\r\n]+)\]", RegexOptions.NonBacktracking);
    internal const double DefaultScaleX = 0.79872;
    internal const double DefaultScaleY = 0.7488;
    public const double RubyScale = 20d / 18;
    private readonly Dictionary<uint, VictoryRoadGlyph> glyphs;
    private readonly Dictionary<(uint Left, uint Right), int> kerning;

    private VictoryRoadFont(int cellHeight, int atlasWidth, int atlasHeight, Dictionary<uint, VictoryRoadGlyph> glyphs,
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
    public VictoryRoadFont? Ruby { get; private set; }
    public double HorizontalScale => Ruby is null ? DefaultScaleX : 1.0;
    public double VerticalScale => Ruby is null ? DefaultScaleY : 0.96;

    public static VictoryRoadFont Read(byte[] data, bool enableRuby = false)
    {
        var document = BinCodec.Read(data, StructureCatalog.Parse("STRUCTURE_VERSION 1;"));
        var font = ReadGroup(document, 0);
        if (enableRuby) font.Ruby = ReadGroup(document, 1);
        return font;
    }

    private static VictoryRoadFont ReadGroup(CfgDocument document, int group)
    {
        static int Value(CfgRow row, int i) => checked((int)row.Values[i].AsInt64());
        var info = document.FindRows("INF").Single(row => Value(row, 0) == group);
        int height = Value(info, 2);
        var glyphs = new Dictionary<uint, VictoryRoadGlyph>();
        foreach (var row in document.FindRows("CHR").Where(row => Value(row, 0) == group))
        {
            glyphs.Add(unchecked((uint)Value(row, 2)),
                new VictoryRoadGlyph(Value(row, 3), Value(row, 4), Value(row, 5), Value(row, 6), Value(row, 7), Value(row, 8)));
        }

        var kerning = document.FindRows("KERN").Where(row => Value(row, 0) == group).ToDictionary(
            row => (unchecked((uint)Value(row, 1)), unchecked((uint)Value(row, 2))), row => Value(row, 3));
        if (height <= 0 || glyphs.Count != Value(info, 4) || glyphs.Values.Any(glyph =>
                glyph.Channel is < 0 or > 3 || glyph.X < 0 || glyph.Y < 0 || glyph.Width < 1 ||
                glyph.X > Value(info, 5) - glyph.Width || glyph.Y > Value(info, 6) - height))
            throw new InvalidDataException(Translate("Ui.TheFontMapDoesNotMatchThe"));
        return new VictoryRoadFont(height, Value(info, 5), Value(info, 6), glyphs, kerning);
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

    public VictoryRoadTextLayout Layout(string input, bool reserveRubyWidth = true)
    {
        HashSet<Rune> missing = [];
        List<VictoryRoadLine> lines = [];
        int order = 0;
        foreach (string line in input.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\\n", "\n").Split('\n'))
        {
            List<(VictoryRoadGlyph Glyph, double X, int Order)> positions = [];
            List<(VictoryRoadGlyph Glyph, double X, int Order)> readings = [];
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
                    List<(VictoryRoadGlyph Glyph, double X, int Order)> reading = [];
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
            lines.Add(new VictoryRoadLine(positions, readings, Extent(positions, advance)));
        }
        return new VictoryRoadTextLayout(lines, missing, order);
    }

    private void Append(ReadOnlySpan<char> text, List<(VictoryRoadGlyph Glyph, double X, int Order)> positions,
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

    private static double Extent(List<(VictoryRoadGlyph Glyph, double X, int Order)> positions, double advance)
    {
        foreach (var (glyph, x, _) in positions)
            advance = Math.Max(advance, x + glyph.Width);
        return advance;
    }

}
