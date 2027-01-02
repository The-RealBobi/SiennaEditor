using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

internal static class G4CharacterMeshReader
{
    private const int MeshSize = 0x50, MaterialSize = 0x10, TextureSlotSize = 6;
    private const int MaximumInfluences = 8;
    private const byte PositionElement = 1, NormalElement = 2, WeightElement = 5, JointElement = 6, ColorElement = 8, UvElement = 10;

    internal static List<CharacterMesh> Read(ReadOnlySpan<byte> model, ReadOnlySpan<byte> geometry)
    {
        try
        {
            if (!model[..4].SequenceEqual("G4MD"u8)) throw Invalid();
            int meshTable = U16(model, 4), meshCount = U16(model, 0x20), materialCount = U16(model, 0x22);
            int indexBase = checked((int)U32(model, 0x5c));
            int baseOffset = U16(model, 0x0a) * 4;
            var meshNames = Names(model, baseOffset + U16(model, 0x84) * 4, meshCount);
            var materialNames = Names(model, baseOffset + U16(model, 0x86) * 4, materialCount);

            int jointNames = baseOffset + U16(model, 0x74) * 4, palettes = baseOffset + U16(model, 0x82) * 4;

            // A material lists its textures by the hash of their names.
            int materials = baseOffset + U16(model, 0x64) * 4, slots = baseOffset + U16(model, 0x68) * 4;
            int textureNames = baseOffset + U16(model, 0x76) * 4;
            var materialTextures = new uint[materialCount][];
            for (int i = 0; i < materialCount; i++)
            {
                int material = materials + i * MaterialSize, slot = slots + U16(model, material + 6) * TextureSlotSize;
                materialTextures[i] = new uint[model[material + 12]];
                for (int j = 0; j < materialTextures[i].Length; j++)
                    materialTextures[i][j] = U32(model, textureNames + model[slot + j * TextureSlotSize] * 4);
            }

            var layouts = new List<Dictionary<byte, (int Offset, uint Format)>>();
            int cursor = meshTable + meshCount * MeshSize;
            for (int i = 0; i < model[0x26]; i++)
            {
                var layout = new Dictionary<byte, (int, uint)>();
                int count = model[cursor + 1];
                for (int j = 0; j < count; j++)
                {
                    int element = cursor + 8 + j * 8;
                    layout.TryAdd(model[element], (U16(model, element + 1), U32(model, element + 4)));
                }
                layouts.Add(layout);
                cursor += 8 + count * 8;
            }

            var meshes = new List<CharacterMesh>();
            for (int i = 0; i < meshCount; i++)
            {
                // Distant versions of a mesh are stored next to the detailed one.
                if (meshNames[i].Contains("_LOD", StringComparison.Ordinal)) continue;
                int mesh = meshTable + i * MeshSize;
                int vertexStart = checked((int)U32(model, mesh)), indexStart = checked(indexBase + (int)U32(model, mesh + 4));
                int vertexCount = checked((int)U32(model, mesh + 8)), indexCount = checked((int)U32(model, mesh + 12));
                int stride = model[mesh + 0x3e];
                var layout = layouts[model[mesh + 0x42]];
                if (stride == 0 || layout.Values.Any(element => element.Offset >= stride) ||
                    vertexStart > geometry.Length - (long)vertexCount * stride ||
                    indexStart > geometry.Length - (long)indexCount * 2 || vertexCount is < 1 or > ushort.MaxValue || indexCount % 3 != 0 ||
                    indexCount > geometry.Length / 2 || !layout.TryGetValue(PositionElement, out var position))
                    throw Invalid();

                int palette = palettes + U16(model, mesh + 0x3a) * 2, flags = U16(model, mesh + 0x3c);
                var joints = new uint[(flags & 0x100) != 0 ? flags & 0xff : 0];
                for (int j = 0; j < joints.Length; j++)
                    joints[j] = U32(model, jointNames + U16(model, palette + j * 2) * 4);
                int influenceCount = 0;
                bool hasWeights = layout.TryGetValue(WeightElement, out var weights);
                bool hasJoints = layout.TryGetValue(JointElement, out var indexed);
                if (hasWeights != hasJoints) throw Invalid();
                if (hasWeights)
                {
                    if (weights.Format != 32 || indexed.Format != 24) throw Invalid();
                    influenceCount = Math.Min(MaximumInfluences,
                        Math.Min(ElementWidth(weights.Offset) / 2, ElementWidth(indexed.Offset)));
                    if (influenceCount == 0) throw Invalid();
                }

                int ElementWidth(int offset) =>
                    layout.Values.Select(element => element.Offset).Where(value => value > offset)
                        .DefaultIfEmpty(stride).Min() - offset;

                var influences = new (int, float)[vertexCount][];
                var positions = new Vector3[vertexCount];
                var normals = new Vector3[vertexCount];
                var uvs = new Vector2[vertexCount];
                var colors = new Vector4[vertexCount];
                for (int v = 0; v < vertexCount; v++)
                {
                    int vertex = vertexStart + v * stride;
                    var point = geometry[(vertex + position.Offset)..];
                    positions[v] = new(F32(point, 0), F32(point, 4), F32(point, 8));
                    var moved = new List<(int Joint, float Weight)>(influenceCount);
                    float totalWeight = 0;
                    for (int j = 0; j < influenceCount; j++)
                    {
                        float weight = U16(geometry, vertex + weights.Offset + j * 2) / 65535f;
                        if (weight == 0) continue;
                        int joint = geometry[vertex + indexed.Offset + j];
                        if (joint == byte.MaxValue) continue;
                        if (joint >= joints.Length) throw Invalid();
                        totalWeight += weight;
                        moved.Add((joint, weight));
                    }
                    for (int j = 0; j < moved.Count; j++)
                        moved[j] = (moved[j].Joint, moved[j].Weight / totalWeight);
                    // A single-joint palette is rigidly bound even without vertex weights.
                    influences[v] = joints.Length == 1 ? [(0, 1f)] : [.. moved];
                    if (layout.TryGetValue(NormalElement, out var normal) && normal.Format == 20)
                    {
                        var value = geometry[(vertex + normal.Offset)..];
                        normals[v] = new(Signed(value, 0), Signed(value, 2), Signed(value, 4));
                    }
                    if (layout.TryGetValue(ColorElement, out var color) && color.Format == 12)
                    {
                        var value = geometry[(vertex + color.Offset)..];
                        colors[v] = new Vector4(value[0], value[1], value[2], value[3]) / 255;
                    }
                    if (layout.TryGetValue(UvElement, out var uv))
                    {
                        var value = geometry[(vertex + uv.Offset)..];
                        uvs[v] = uv.Format switch
                        {
                            2 or 3 => new(F32(value, 0), F32(value, 4)),
                            12 => new(value[0] / 255f, value[1] / 255f),
                            14 => new(U16(value, 0) / 65535f, U16(value, 2) / 65535f),
                            18 or 20 => new(Signed(value, 0), Signed(value, 2)),
                            _ => throw Invalid()
                        };
                    }
                }

                var indices = new ushort[indexCount];
                for (int j = 0; j < indexCount; j++)
                {
                    indices[j] = U16(geometry, indexStart + j * 2);
                    if (indices[j] >= vertexCount) throw Invalid();
                }
                int used = model[mesh + 0x43];
                meshes.Add(new(meshNames[i], materialNames[used], materialTextures[used], positions, normals, uvs, colors, indices, joints, influences));
            }
            return meshes;
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException(Translate("Ui.UnsupportedCharacterModel"), error);
        }
    }

    private static string[] Names(ReadOnlySpan<byte> data, int table, int count)
    {
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            var text = data[(table + U16(data, table + i * 2))..];
            names[i] = Encoding.ASCII.GetString(text[..text.IndexOf((byte)0)]);
        }
        return names;
    }

    private static InvalidDataException Invalid() => new(Translate("Ui.UnsupportedCharacterModel"));
    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    private static float F32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
    private static float Signed(ReadOnlySpan<byte> data, int offset) =>
        Math.Max(-1f, BinaryPrimitives.ReadInt16LittleEndian(data[offset..]) / 32767f);
}
