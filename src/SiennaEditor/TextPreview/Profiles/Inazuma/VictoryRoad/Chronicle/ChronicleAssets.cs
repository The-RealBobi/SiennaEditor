using static SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.VictoryRoadPreviewTextures;
using SkiaSharp;
using BCnEncoder.Decoder;
using VictoryTool.G4.Textures;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal sealed record ChronicleAssets(VictoryRoadFont Font, SKImage[] Atlas, ChronicleBackdrop Background, byte[] Cursor) : IDisposable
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
        var (background, cursor) = await BuildVisuals(resources, new BcDecoder(), token);
        var (font, atlas) = ReadFont(resources[metricsPath], resources[atlasPath], fontName, token);
        return new(font, atlas, background, cursor);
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
            var (texture, region) = FindSprite(document, name);
            return CropSprite(await Decode(texture), region, isMask);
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
