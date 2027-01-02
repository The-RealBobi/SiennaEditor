using BCnEncoder.Decoder;
using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;
using SkiaSharp;
using VictoryTool.G4.Textures;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

internal sealed record InMatchWindow(SKImage Base, SKImage Line, SKImage Name, SKImage PortraitMask, SKImage[] Patterns) : IDisposable
{
    public void Dispose()
    {
        foreach (var image in (IEnumerable<SKImage>)[Base, Line, Name, PortraitMask, .. Patterns]) image.Dispose();
    }
}

internal sealed record InMatchAssets(VictoryRoadFont Font, SKImage[] Atlas, InMatchWindow Player, InMatchWindow Rival) : IDisposable
{
    private const string PlayerPath = "data/dx11/menu/10_win/win01/win01_15/win01_15.g4tx";
    private const string RivalPath = "data/dx11/menu/10_win/win01/win01_16/win01_16.g4tx";

    public static async Task<InMatchAssets> Load(PreviewDumpSettings settings, string fontName, CancellationToken token)
    {
        string metricsPath = $"data/common/font/font/{fontName}/font.cfg.bin";
        string atlasPath = $"data/dx11/font/{fontName}/font.g4tx";
        var resources = new PreviewDump(settings).ReadResources([metricsPath, atlasPath, PlayerPath, RivalPath],
            metricsPath, atlasPath, token);
        var decoder = new BcDecoder();
        InMatchWindow? player = null, rival = null;
        try
        {
            player = await ReadWindow(resources[PlayerPath], "win_talk_base_p01", "win_talk_line01", "win_icon_chr_msk_p01");
            rival = await ReadWindow(resources[RivalPath], "win_talk_base_e01", "win_talk_line02", "win_icon_chr_msk_e01");
            var (font, atlas) = VictoryRoadPreviewTextures.ReadFont(resources[metricsPath], resources[atlasPath], fontName, token);
            return new(font, atlas, player, rival);
        }
        catch
        {
            player?.Dispose();
            rival?.Dispose();
            throw;
        }

        async Task<InMatchWindow> ReadWindow(byte[] data, string baseName, string lineName, string maskName)
        {
            var document = G4TxDocument.Read(data.AsSpan());
            var decoded = new Dictionary<G4TextureEntry, VictoryRoadPreviewTextures.DecodedTexture>();
            return new(await Sprite(baseName), await Sprite(lineName), await Sprite("win_name_base02"),
                await Sprite(maskName, isMask: true),
                [await Sprite("win_talk_base_ptn01"), await Sprite("win_talk_base_ptn02"), await Sprite("win_talk_base_ptn03")]);

            async Task<SKImage> Sprite(string name, bool isMask = false)
            {
                token.ThrowIfCancellationRequested();
                var (texture, region) = VictoryRoadPreviewTextures.FindSprite(document, name);
                if (!decoded.TryGetValue(texture, out var image))
                    decoded.Add(texture, image = await VictoryRoadPreviewTextures.DecodeDds(decoder, texture, token));
                return VictoryRoadPreviewTextures.CropSprite(image, region, isMask);
            }
        }
    }

    public void Dispose()
    {
        foreach (var plane in Atlas) plane.Dispose();
        Player.Dispose();
        Rival.Dispose();
    }
}
