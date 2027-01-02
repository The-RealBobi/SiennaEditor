using System.Numerics;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

internal sealed record CharacterMesh(string Name, string Material, uint[] Textures, Vector3[] Positions, Vector3[] Normals, Vector2[] Uvs,
    Vector4[] Colors, ushort[] Indices, uint[] Joints, (int Joint, float Weight)[][] Influences);

internal sealed record CharacterTexture(int Width, int Height, byte[] BgraPixels)
{
    internal Vector4 Sample(Vector2 uv)
    {
        float x = (uv.X - MathF.Floor(uv.X)) * Width - 0.5f, y = (uv.Y - MathF.Floor(uv.Y)) * Height - 0.5f;
        int left = (int)MathF.Floor(x), top = (int)MathF.Floor(y);
        return Vector4.Lerp(Vector4.Lerp(Pixel(left, top), Pixel(left + 1, top), x - left),
            Vector4.Lerp(Pixel(left, top + 1), Pixel(left + 1, top + 1), x - left), y - top);
    }

    private Vector4 Pixel(int x, int y)
    {
        int at = ((y + Height) % Height * Width + (x + Width) % Width) * 4;
        return new Vector4(BgraPixels[at + 2], BgraPixels[at + 1], BgraPixels[at], BgraPixels[at + 3]) / 255;
    }
}

/// <summary>Color plus the painted shadows, the reflection and the mask that says where it shows.</summary>
internal sealed record CharacterMaterial(CharacterTexture? Color, CharacterTexture? Shading,
    CharacterTexture? Reflection, CharacterTexture? ReflectionMask);

/// <summary>A mesh with its textures, or with one flat color when it is bare skin.</summary>
internal sealed record CharacterPart(CharacterMesh Mesh, CharacterMaterial Material, Vector3? Skin);

/// <summary>The posed head and clothes, and the kind of body that decides how the camera frames them.</summary>
internal enum ExpressionSurface { Face, Mouth }

internal sealed record CharacterModel(IReadOnlyList<CharacterPart> Parts, int BodyType, int[]? FaceTextures = null, bool HasHighQuality = false, bool HasStandard = true, bool UsesHighQuality = false)
{
    internal const int ExpressionColumns = 4;
    internal const int ExpressionRows = 2;
    internal const int ExpressionSlots = ExpressionColumns * ExpressionRows;

    internal bool SupportsExpression(ExpressionSurface surface) => Parts.Any(part => ExpressionFor(part) == surface);

    internal static ExpressionSurface? ExpressionFor(CharacterPart part)
    {
        if (part.Material.Color is not { Width: > 0, Height: > 0 } texture ||
            texture.Width * ExpressionRows != texture.Height * ExpressionColumns ||
            texture.Width % ExpressionColumns != 0 || texture.Height % ExpressionRows != 0) return null;
        return part.Mesh.Name switch
        {
            "eye_10" => ExpressionSurface.Face,
            "mouth_10" => ExpressionSurface.Mouth,
            _ => null
        };
    }
}
