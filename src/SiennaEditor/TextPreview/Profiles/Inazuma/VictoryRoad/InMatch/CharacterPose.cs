using System.IO.Hashing;
using System.Numerics;
using System.Text;
using VictoryTool.G4.Animations;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

/// <summary>A skeleton placed in the first frame of an animation.</summary>
internal sealed class CharacterPose
{
    private readonly Dictionary<uint, Matrix4x4> joints = [];

    internal static uint Key(string joint) => Crc32.HashToUInt32(Encoding.ASCII.GetBytes(joint));

    /// <returns>The pose, or null when the package does not have that animation.</returns>
    internal static CharacterPose? Read(byte[] skeleton, byte[] package, string animation)
    {
        foreach (var resource in G4pkAnimationPackage.Read(package).Resources)
        {
            var bank = G4mtAnimationBank.Read(resource.Content.Span);
            if (bank.Clips.FirstOrDefault(clip => clip.Name == animation) is { } clip)
            {
                if ((clip.Flags & 1) != 0) throw new NotSupportedException("Additive G4MT poses require a base pose.");
                return new(G4skSkeletonReader.Read(skeleton).Nodes, bank, clip);
            }
        }
        return null;
    }

    private CharacterPose(IReadOnlyList<G4skNode> nodes, G4mtAnimationBank bank, G4mtClip clip)
    {
        var tracks = new Dictionary<uint, G4mtTargetInfo>();
        foreach (var track in bank.TargetInfos.Skip(clip.TargetInfoStart).Take(clip.TargetInfoCount))
            tracks.TryAdd(bank.TargetHashes[track.TargetIndex], track);

        var placed = new Matrix4x4[nodes.Count];
        var animatedScales = new Vector3[nodes.Count];
        var hasTrack = new bool[nodes.Count];
        foreach (var node in nodes)
        {
            uint key = Key(node.Name);
            var values = node.LocalSrt;
            var scale = new Vector3(values[0], values[1], values[2]);
            var rotation = new Quaternion(values[4], values[5], values[6], values[7]);
            var translation = new Vector3(values[8], values[9], values[10]);
            bool hasScale = false;
            if (tracks.TryGetValue(key, out var track))
            {
                hasTrack[node.Index] = true;
                for (int channel = track.ChannelStart; channel < track.ChannelStart + track.ChannelCount; channel++)
                {
                    float[] value = bank.SampleChannel(channel, clip.StartFrame);
                    if (value.Length == 0) continue;
                    switch (bank.Channels[channel].Type)
                    {
                        case >= 1 and <= 3 and var axis:
                            scale[axis - 1] = value[0];
                            hasScale = true;
                            break;
                        case 9 when value.Length == 4: rotation = new(value[0], value[1], value[2], value[3]); break;
                        case >= 10 and <= 12 and var axis: translation[axis - 10] = value[0]; break;
                    }
                }
            }

            // G4_Blender converts animated cumulative scale to local scale against the
            // parent's sampled track before composing the hierarchy.
            animatedScales[node.Index] = scale;
            if (hasScale && node.ParentIndex is { } scaleParent && hasTrack[scaleParent])
            {
                var parentScale = animatedScales[scaleParent];
                for (int axis = 0; axis < 3; axis++)
                    if (MathF.Abs(parentScale[axis]) > 1e-9f) scale[axis] /= parentScale[axis];
            }
            var local = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) *
                Matrix4x4.CreateTranslation(translation);
            placed[node.Index] = node.ParentIndex is { } parent ? local * placed[parent] : local;
            joints[key] = Matrix(node.InverseBindMatrix) * placed[node.Index];
        }
    }

    /// <summary>Moves a mesh with the skeleton. Joints that the body lacks follow the given one.</summary>
    internal CharacterMesh Apply(CharacterMesh mesh, string fallbackJoint)
    {
        var fallback = joints.GetValueOrDefault(Key(fallbackJoint), Matrix4x4.Identity);
        var matrices = mesh.Joints.Select(joint => joints.GetValueOrDefault(joint, fallback)).ToArray();
        var positions = new Vector3[mesh.Positions.Length];
        var normals = new Vector3[positions.Length];
        for (int i = 0; i < positions.Length; i++)
        {
            foreach (var (joint, weight) in mesh.Influences[i])
            {
                positions[i] += Vector3.Transform(mesh.Positions[i], matrices[joint]) * weight;
                normals[i] += Vector3.TransformNormal(mesh.Normals[i], matrices[joint]) * weight;
            }
            if (mesh.Influences[i].Length == 0)
            {
                positions[i] = Vector3.Transform(mesh.Positions[i], fallback);
                normals[i] = Vector3.TransformNormal(mesh.Normals[i], fallback);
            }
            normals[i] = normals[i].LengthSquared() > 0 ? Vector3.Normalize(normals[i]) : Vector3.UnitY;
        }
        return mesh with { Positions = positions, Normals = normals };
    }

    // The files keep three rows of a matrix that multiplies column vectors.
    private static Matrix4x4 Matrix(float[] m) =>
        new(m[0], m[4], m[8], 0, m[1], m[5], m[9], 0, m[2], m[6], m[10], 0, m[3], m[7], m[11], 1);
}
