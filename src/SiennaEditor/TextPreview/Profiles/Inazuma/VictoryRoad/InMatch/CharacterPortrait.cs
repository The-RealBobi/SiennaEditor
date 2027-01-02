using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

/// <summary>Draws the head and shoulders of a character as the dialogue window does.</summary>
internal static class CharacterPortrait
{
    // Drawn large and then reduced, so that smooth curves are not mistaken for folds.
    private const int Side = 1824;
    private const int LineReach = 2;

    // The soccer scripts choose a camera for each body type: its height and how far it is, in meters.
    private static readonly (float Height, float Distance)[] Cameras =
    [
        (1.10f, 1.7f), (1.10f, 1.7f), (0.86f, 1.6f), (0.86f, 1.6f), (1.30f, 1.8f), (1.49f, 2.4f),
        (1.45f, 2.4f), (1.26f, 1.8f), (1.49f, 2.4f), (1.45f, 2.4f), (0.86f, 1.5f), (0.86f, 1.5f),
        (1.26f, 2.5f), (1.26f, 2.5f), (1.30f, 1.8f), (1.26f, 1.8f), (1.49f, 2.4f), (1.49f, 2.4f)
    ];
    private const float HalfFieldOfView = 12.5f * MathF.PI / 180;
    private const float Turn = 35 * MathF.PI / 180;

    private const float SkinInset = 0.02f;
    private const float OutlineWidth = 0.0036f;
    private const float OutlineInset = 0.004f;
    private const float ZoneLine = 0.75f, FoldLine = 0.5f;

    internal static SKImage Render(CharacterModel model, int size, bool facesLeft, CancellationToken token, int faceExpression = 0, int mouthExpression = 0)
    {
        const int side = Side;
        var depth = new float[side * side];
        Array.Fill(depth, float.NegativeInfinity);
        var colors = new Vector3[side * side];
        // Part of the model (from the vertex color), how much it faces the camera, and whether it can have lines.
        var zones = new Vector4[side * side];

        var camera = Cameras[model.BodyType < Cameras.Length ? model.BodyType : 0];
        float focus = side / 2f / MathF.Tan(HalfFieldOfView);
        var turn = Matrix4x4.CreateRotationY(facesLeft ? -Turn : Turn);

        foreach (var part in model.Parts)
        {
            token.ThrowIfCancellationRequested();
            var mesh = part.Mesh;
            int expression = CharacterModel.ExpressionFor(part) switch
            {
                ExpressionSurface.Face => faceExpression,
                ExpressionSurface.Mouth => mouthExpression,
                _ => 0
            };
            var expressionOffset = expression > 0
                ? new Vector2((float)(expression % CharacterModel.ExpressionColumns) / CharacterModel.ExpressionColumns,
                    (float)(expression / CharacterModel.ExpressionColumns) / CharacterModel.ExpressionRows)
                : Vector2.Zero;
            int count = mesh.Positions.Length;
            var points = new Vector3[count];
            var rims = new Vector3[count];
            var normals = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                var (position, normal) = (mesh.Positions[i], mesh.Normals[i]);
                // Skin shares its shape with the clothes that cover it.
                if (part.Skin is not null) position -= normal * SkinInset / 2;
                normals[i] = Vector3.TransformNormal(normal, turn);
                points[i] = Project(position);
                rims[i] = Project(position + normal * (OutlineWidth * mesh.Colors[i].Z));
            }

            bool isMouth = mesh.Name.StartsWith("mouth", StringComparison.Ordinal);
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                if (!isMouth && part.Skin is null) Triangle(rims, a, b, c, outline: true, -OutlineInset);
                Triangle(points, a, b, c, outline: false, isMouth ? 0.001f : part.Skin is null ? 0 : -SkinInset);
            }

            Vector3 Project(Vector3 position)
            {
                var view = Vector3.Transform(position, turn);
                float zoom = focus / (camera.Distance - view.Z);
                return new(side / 2f + view.X * zoom, side / 2f - (view.Y - camera.Height) * zoom, view.Z);
            }

            void Triangle(Vector3[] at, int a, int b, int c, bool outline, float bias)
            {
                Vector3 p = at[a], q = at[b], r = at[c];
                float area = (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
                // The outline is the back of a slightly larger copy of the mesh.
                if (MathF.Abs(area) < 1e-6f || outline && area < 0) return;
                int left = Math.Max(0, (int)MathF.Floor(MathF.Min(p.X, MathF.Min(q.X, r.X))));
                int right = Math.Min(side - 1, (int)MathF.Ceiling(MathF.Max(p.X, MathF.Max(q.X, r.X))));
                int top = Math.Max(0, (int)MathF.Floor(MathF.Min(p.Y, MathF.Min(q.Y, r.Y))));
                int bottom = Math.Min(side - 1, (int)MathF.Ceiling(MathF.Max(p.Y, MathF.Max(q.Y, r.Y))));
                for (int y = top; y <= bottom; y++)
                {
                    for (int x = left; x <= right; x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        float u = ((q.X - px) * (r.Y - py) - (q.Y - py) * (r.X - px)) / area;
                        float v = ((r.X - px) * (p.Y - py) - (r.Y - py) * (p.X - px)) / area;
                        float w = 1 - u - v;
                        if (u < 0 || v < 0 || w < 0) continue;
                        float z = p.Z * u + q.Z * v + r.Z * w + bias;
                        int pixel = y * side + x;
                        if (z <= depth[pixel]) continue;

                        if (outline)
                            (colors[pixel], zones[pixel]) = (Vector3.Zero, Vector4.Zero);
                        else
                        {
                            var uv = mesh.Uvs[a] * u + mesh.Uvs[b] * v + mesh.Uvs[c] * w + expressionOffset;
                            var zone = mesh.Colors[a] * u + mesh.Colors[b] * v + mesh.Colors[c] * w;
                            var normal = Vector3.Normalize(normals[a] * u + normals[b] * v + normals[c] * w);
                            if (part.Skin is null && part.Material.Color?.Sample(uv).W < 0.5f) continue;
                            colors[pixel] = CharacterToon.Shade(part, uv, zone.W, normal);
                            zones[pixel] = new(zone.X, zone.Y, normal.Z, isMouth ? 0 : 1);
                        }
                        depth[pixel] = z;
                    }
                }
            }
        }

        var lines = new float[side * side];
        for (int y = LineReach; y < side - LineReach; y++)
        {
            for (int x = LineReach; x < side - LineReach; x++)
            {
                int pixel = y * side + x;
                float strength = Math.Max(Line(pixel, 1), Line(pixel, side));
                if (strength == 0) continue;
                for (int row = pixel - LineReach / 2 * side; row <= pixel + LineReach / 2 * side; row += side)
                    for (int next = row - LineReach / 2; next <= row + LineReach / 2; next++)
                        lines[next] = Math.Max(lines[next], strength);
            }
        }

        token.ThrowIfCancellationRequested();
        var pixels = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                int pixel = y * side + x;
                if (float.IsNegativeInfinity(depth[pixel])) continue;
                var color = Vector3.Clamp(colors[pixel] * (1 - lines[pixel]), Vector3.Zero, Vector3.One) * 255;
                pixels[pixel * 4] = (byte)color.Z;
                pixels[pixel * 4 + 1] = (byte)color.Y;
                pixels[pixel * 4 + 2] = (byte)color.X;
                pixels[pixel * 4 + 3] = 255;
            }
        }

        using var large = new SKBitmap(new SKImageInfo(side, side, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(pixels, 0, large.GetPixels(), pixels.Length);
        using var small = large.Resize(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        small.SetImmutable();
        return SKImage.FromBitmap(small);

        // Lines separate the painted zones of the model and the folds where the surface turns at once.
        float Line(int pixel, int step)
        {
            var (before, here, next, after) = (zones[pixel - step], zones[pixel], zones[pixel + step], zones[pixel + 2 * step]);
            if (before.W == 0 || here.W == 0 || next.W == 0 || after.W == 0) return 0;
            // A gradual change inside a triangle is not an edge.
            if (Zone(here, next) > 0.02f + 3 * (Zone(before, here) + Zone(next, after))) return ZoneLine;
            float turned = MathF.Abs(next.Z - here.Z);
            float around = MathF.Abs(here.Z - before.Z) + MathF.Abs(after.Z - next.Z);
            return turned > 0.15f + 3 * around ? FoldLine : 0;

            static float Zone(Vector4 a, Vector4 b) => MathF.Abs(a.X - b.X) + MathF.Abs(a.Y - b.Y);
        }
    }
}
