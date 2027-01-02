using System.Numerics;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

/// <summary>
/// The game's chr_toon_metal pixel shader, without point lights or cast shadows,
/// under the light of its dialogue portraits (light_2d_capture).
/// </summary>
internal static class CharacterToon
{
    private static readonly Vector3 LightDirection = new(0.358f, 0.614f, 0.703f);
    private static readonly Vector3 Shadow = new(0.77f, 0.70f, 0.65f);
    private static readonly Vector3 DeepShadow = new(0.62f, 0.54f, 0.50f);
    private static readonly Vector3 Luminance = new(0.29891f, 0.58661f, 0.11448f);
    private const float ShadowOffset = 0.5f, DeepShadowOffset = 0.55f;
    private const float Highlight = 0.1f, HighlightStart = 1.5f;
    private const float UnderRim = 0.07f, UnderRimStart = 1.45f, UnderRimSharpness = 300;
    private const float PaintedStrength = 0.25f, PaintedWeight = 0.65f;
    private const float AddedLight = 0.5f, ShadowLightening = 0.1f, ShadowRemoval = 0.2f;

    // Where the two rows of chrGrd_01 used by the characters go from shadow to light.
    private const float ShadowEdge = 386f / 512, DeepShadowEdge = 271f / 512, EdgeSoftness = 1.5f / 512;

    internal static Vector3 Shade(CharacterPart part, Vector2 uv, float vertexShade, Vector3 normal)
    {
        var material = part.Material;
        var color = part.Skin ?? (material.Color is { } texture ? Rgb(texture.Sample(uv)) : Vector3.One);
        var painted = material.Shading?.Sample(uv) ?? Vector4.One;
        float light = Vector3.Dot(normal, LightDirection);
        float grazing = 1 - Math.Clamp(normal.Z, 0, 1);

        float open = Math.Clamp(2 * painted.X * vertexShade, 0, 1);
        float paintedLight = PaintedWeight * open + (open - 1) * PaintedStrength;
        float lit = (light * (1 - PaintedWeight) + paintedLight) * 0.5f + 0.5f;
        float deepLit = lit + painted.Y * (1 - lit);
        float shadow = InShadow(lit - ShadowOffset + 0.5f, ShadowEdge);
        float deep = InShadow(deepLit - DeepShadowOffset + 0.5f, DeepShadowEdge);

        float luminance = Vector3.Dot(color, Luminance);
        var tint = Vector3.Lerp(Shadow * shadow, DeepShadow, deep) + new Vector3(luminance * ShadowLightening);
        var shaded = color * Vector3.Lerp(Vector3.One, tint, shadow);
        var result = Vector3.Lerp(shaded, color, Math.Min(1, luminance * ShadowRemoval + painted.Z));

        float added = lit + Math.Clamp(grazing * light, 0, 1) > HighlightStart ? Highlight : 0;
        float below = (paintedLight - light * (1 - PaintedWeight)) * 0.5f + Math.Clamp(-grazing * light, 0, 1) + 0.5f;
        added += UnderRim * Math.Clamp((below - UnderRimStart) * UnderRimSharpness, 0, 1);
        result += Vector3.Lerp(new(added), result * added, AddedLight);

        if (material.Reflection is { } reflection && material.ReflectionMask is { } mask)
            result += Rgb(reflection.Sample(new(normal.X * 0.5f + 0.5f, normal.Y * 0.5f + 0.5f))) *
                Rgb(mask.Sample(uv)) * (1 - shadow);
        return result;
    }

    private static float InShadow(float light, float edge) => Math.Clamp((edge - light) / (2 * EdgeSoftness) + 0.5f, 0, 1);
    private static Vector3 Rgb(Vector4 value) => new(value.X, value.Y, value.Z);
}
