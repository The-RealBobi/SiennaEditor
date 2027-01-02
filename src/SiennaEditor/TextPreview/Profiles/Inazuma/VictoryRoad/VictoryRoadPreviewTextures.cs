using System.Runtime.InteropServices;
using BCnEncoder.Decoder;
using SkiaSharp;
using VictoryTool.G4.Textures;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal static class VictoryRoadPreviewTextures
{
    internal static (VictoryRoadFont Font, SKImage[] Atlas) ReadFont(byte[] metrics, byte[] atlasData, string fontName, CancellationToken token)
    {
        var font = VictoryRoadFont.Read(metrics, enableRuby: fontName == "font_ja");
        var fontTexture = G4TxDocument.Read(atlasData.AsSpan()).Textures.Single();

        byte[] pixels = ReadFontPixels(fontTexture);
        if (fontTexture.Width != font.AtlasWidth || fontTexture.Height != font.AtlasHeight ||
            (font.Ruby is { } ruby && (ruby.AtlasWidth != font.AtlasWidth || ruby.AtlasHeight != font.AtlasHeight)))
            throw new InvalidDataException(Translate("Ui.TheFontMapDoesNotMatchThe"));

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
            return (font, atlas.ToArray());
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

    internal static async Task<DecodedTexture> DecodeDds(BcDecoder decoder, G4TextureEntry texture, CancellationToken token)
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

    internal static (G4TextureEntry Texture, G4SubTextureEntry? Region) FindSprite(G4TxDocument document, string name)
    {
        var region = document.SubTextures.FirstOrDefault(sprite => sprite.Name == name);
        return (region is null ? document.Textures.Single(texture => texture.Name == name)
            : document.Textures[region.ParentTextureIndex], region);
    }

    internal static SKImage CropSprite(DecodedTexture image, G4SubTextureEntry? region, bool isMask)
    {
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

    internal sealed record DecodedTexture(int Width, int Height, byte[] BgraPixels)
    {
        public int Stride => Width * 4;
    }
}
