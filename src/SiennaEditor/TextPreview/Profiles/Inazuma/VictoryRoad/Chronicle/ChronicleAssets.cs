using System.Runtime.InteropServices;
using SkiaSharp;
using BCnEncoder.Decoder;
using VictoryTool.G4.Textures;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal sealed record ChronicleAssets(ChronicleFont Font, SKImage[] Atlas, ChronicleBackdrop Background, byte[] Cursor) : IDisposable
{
    const string BackgroundPath = "data/dx11/menu/10_win/win20/win20_04/win20_04.g4tx";
    const string MotionPath = "data/common/menu/10_win/win20/win20_04/win20_04.g4pkm";
    const string CursorPath = "data/dx11/menu/10_win/win00/win00_03/win00_03.g4tx";
    const string DialoguePath = "data/dx11/menu/10_win/win01/win01_03/win01_03.g4tx";

    public static async Task<ChronicleAssets> Load(PreviewDumpSettings settings, string fontName, CancellationToken token)
    {
        var dump = new PreviewDump(settings);
        string metricsPath = $"data/common/font/font/{fontName}/font.cfg.bin";
        string atlasPath = $"data/dx11/font/{fontName}/font.g4tx";
        var resources = dump.ReadResources([metricsPath, atlasPath, BackgroundPath, MotionPath, CursorPath, DialoguePath],
            metricsPath, atlasPath, token);
        byte[] metrics = resources[metricsPath];
        byte[] atlasData = resources[atlasPath];

        var font = ChronicleFont.Read(metrics, enableRuby: fontName == "font_ja");
        var decoder = new BcDecoder();
        var fontTexture = G4TxDocument.Read(atlasData.AsSpan()).Textures.Single();

        byte[] pixels = ReadFontPixels(fontTexture);
        if (fontTexture.Width != font.AtlasWidth || fontTexture.Height != font.AtlasHeight ||
            (font.Ruby is { } ruby && (ruby.AtlasWidth != font.AtlasWidth || ruby.AtlasHeight != font.AtlasHeight)))
            throw new InvalidDataException(Translate("Ui.TheFontMapDoesNotMatchThe"));

        var (background, cursor) = await BuildVisuals(resources, decoder, token);
        var atlas = new List<SKImage>(4);
        try
        {
            int length = font.AtlasWidth * font.AtlasHeight;
            foreach (int channel in new[] { 2, 1, 0, 3 })
            {
                token.ThrowIfCancellationRequested();
                using var plane = new SKBitmap(new SKImageInfo(font.AtlasWidth, font.AtlasHeight, SKColorType.Alpha8, SKAlphaType.Premul));
                byte[] coverage = new byte[length];
                for (int i = 0; i < length; i++)
                    coverage[i] = pixels[i * 4 + channel];
                Marshal.Copy(coverage, 0, plane.GetPixels(), coverage.Length);
                plane.SetImmutable();
                atlas.Add(SKImage.FromBitmap(plane));
            }
            return new(font, atlas.ToArray(), background, cursor);
        }
        catch
        {
            foreach (var plane in atlas) plane.Dispose();
            throw;
        }
    }

    private static byte[] ReadFontPixels(G4TextureEntry texture)
    {
        var data = texture.Payload.Span;
        static uint Read(ReadOnlySpan<byte> bytes, int offset) =>
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
        int length = texture.Width * texture.Height * 4;
        if (data.Length < 128 || !data[..4].SequenceEqual("DDS "u8) || Read(data, 12) != texture.Height ||
            Read(data, 16) != texture.Width || Read(data, 88) != 32 || Read(data, 92) != 0xff0000 ||
            Read(data, 96) != 0xff00 || Read(data, 100) != 0xff || Read(data, 104) != 0xff000000 ||
            (Read(data, 80) & 4) != 0 || data.Length - 128 < length)
            throw new InvalidDataException(Translate("Ui.UnsupportedFontAtlasLayout"));
        return data.Slice(128, length).ToArray();
    }

    private static async Task<DecodedTexture> DecodeDds(BcDecoder decoder, G4TextureEntry texture, CancellationToken token)
    {
        if (texture.PayloadKind != G4TexturePayloadKind.Dds || texture.Payload.Length < 128)
            throw new InvalidDataException(Translate("Ui.UnsupportedPreviewTexture"));

        var header = texture.Payload.Span;
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || width != texture.Width || height != texture.Height)
            throw new InvalidDataException(Translate("Ui.UnsupportedPreviewTexture"));

        using var stream = new MemoryStream(texture.Payload.ToArray(), writable: false);
        var decoded = await decoder.Decode2DAsync(stream, token);
        if (decoded.Width != width || decoded.Height != height)
            throw new InvalidDataException(Translate("Ui.UnsupportedPreviewTexture"));

        var pixels = decoded.Span;
        byte[] bgra = new byte[width * height * 4];
        int offset = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++, offset += 4)
            {
                var pixel = pixels[y, x];
                (bgra[offset], bgra[offset + 1], bgra[offset + 2], bgra[offset + 3]) = (pixel.b, pixel.g, pixel.r, pixel.a);
            }
        }

        return new(width, height, bgra);
    }

    private sealed record DecodedTexture(int Width, int Height, byte[] BgraPixels)
    {
        public int Stride => Width * 4;
    }

    private static async Task<(ChronicleBackdrop Background, byte[] Cursor)> BuildVisuals(IReadOnlyDictionary<string, byte[]> resources, BcDecoder decoder, CancellationToken token)
    {
        var background = G4TxDocument.Read(resources[BackgroundPath].AsSpan());
        var dialogue = G4TxDocument.Read(resources[DialoguePath].AsSpan());
        var cache = new Dictionary<G4TextureEntry, DecodedTexture>();
        using var rendered = SKSurface.Create(new SKImageInfo(1920, 384, SKColorType.Bgra8888));
        rendered.Canvas.Clear(SKColors.Black);

        var motion = ChronicleMotion.Read(resources[MotionPath]);
        var masks = new Dictionary<string, byte[]>();
        var layers = new List<ChronicleBackdropLayer>();

        async Task<DecodedTexture> Decode(G4TextureEntry texture)
        {
            token.ThrowIfCancellationRequested();
            if (!cache.TryGetValue(texture, out var decoded))
                cache.Add(texture, decoded = await DecodeDds(decoder, texture, token));
            return decoded;
        }

        async Task<SKImage> Sprite(G4TxDocument document, string name, bool isMask = false)
        {
            var region = document.SubTextures.FirstOrDefault(sprite => sprite.Name == name);
            var image = await Decode(region is null ? document.Textures.Single(texture => texture.Name == name)
                : document.Textures[region.ParentTextureIndex]);
            int left = region?.X ?? 0, top = region?.Y ?? 0;
            int width = region?.Width ?? image.Width, height = region?.Height ?? image.Height;
            if (left < 0 || top < 0 || width <= 0 || height <= 0 ||
                left + width > image.Width || top + height > image.Height)
                throw new InvalidDataException(Translate("Ui.AChronicleSpriteLiesOutsideItsAtlas"));
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            for (int row = 0; row < height; row++)
            {
                var pixels = image.BgraPixels.AsSpan((top + row) * image.Stride + left * 4, width * 4);
                if (isMask)
                {
                    for (int col = 0; col < width; col++)
                    {
                        byte coverage = pixels[col * 4 + 2];
                        bitmap.SetPixel(col, row, SKColors.White.WithAlpha(coverage));
                    }
                }
                else
                    Marshal.Copy(image.BgraPixels, (top + row) * image.Stride + left * 4,
                        bitmap.GetPixels() + row * bitmap.RowBytes, pixels.Length);
            }

            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }

        async Task Draw(G4TxDocument document, string name, int x, int y, int width, int height, SKCanvas target)
        {
            using var sprite = await Sprite(document, name);
            target.DrawImage(sprite, new SKRect(x, y, x + width, y + height), new SKSamplingOptions(SKFilterMode.Linear));
        }

        async Task AddLayer(string name, int x, int y, int width, int height, string maskName,
            ChronicleCurve mask, ChronicleCurve? alpha = null)
        {
            if (!masks.ContainsKey(maskName))
            {
                using var maskImage = await Sprite(background, maskName, isMask: true);
                masks.Add(maskName, Encode(maskImage));
            }

            using var sprite = await Sprite(background, name);
            layers.Add(new(Encode(sprite), maskName, new Avalonia.Rect(x, y, width, height), mask, alpha));
        }

        await Draw(background, "b_eve_bg01_d", -360, 19, 2640, 424, rendered.Canvas);
        byte[] baseImage = Encode(rendered);
        for (int index = 1; index <= 3; index++)
        {
            ChronicleCurve alpha = motion.HexAlpha[index - 1];
            await AddLayer($"b_eve_hex0{index}_l", -360, -484, 1292, 928, "b_eve_hex_msk01", motion.HexMask, alpha);
            await AddLayer($"b_eve_hex0{index}_r", 1440, -484, 840, 928, "b_eve_hex_msk01", motion.HexMask, alpha);
        }

        await AddLayer("icon_b_eve_chronicle01", 1177, -72, 748, 516, "icon_b_eve_chronicle_msk01", motion.PlanetMask);
        await AddLayer("b_eve_splash01_l", -360, -328, 948, 772, "b_eve_splash_msk01_l", motion.LeftSplashMask);
        await AddLayer("b_eve_splash01_r", 1328, -268, 952, 712, "b_eve_splash_msk01_r", motion.RightSplashMask);
        rendered.Canvas.Clear(SKColors.Transparent);
        await Draw(background, "b_eve_line02", -360, -2, 2640, 64, rendered.Canvas);
        await Draw(dialogue, "win_name_base01", 435, 14, 350, 130, rendered.Canvas);
        await Draw(dialogue, "win_line02", 336, 75, 1260, 28, rendered.Canvas);
        var backdrop = new ChronicleBackdrop(baseImage, Encode(rendered), masks, layers);
        var cursor = G4TxDocument.Read(resources[CursorPath].AsSpan());
        using var cursorSurface = SKSurface.Create(new SKImageInfo(104, 104, SKColorType.Bgra8888));
        cursorSurface.Canvas.Clear(SKColors.Transparent);
        await Draw(cursor, "win_cur01", 0, 0, 104, 104, target: cursorSurface.Canvas);
        return (backdrop, Encode(cursorSurface));
    }

    private static byte[] Encode(SKSurface surface)
    {
        using var image = surface.Snapshot();
        return Encode(image);
    }

    private static byte[] Encode(SKImage image)
    {
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    public void Dispose()
    {
        foreach (var plane in Atlas) plane.Dispose();
    }
}
