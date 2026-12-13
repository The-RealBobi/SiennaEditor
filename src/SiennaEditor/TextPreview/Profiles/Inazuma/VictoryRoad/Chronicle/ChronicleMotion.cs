using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using VictoryTool.G4.Packages;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;

internal sealed record ChronicleMotion(ChronicleCurve[] HexAlpha, ChronicleCurve HexMask, ChronicleCurve PlanetMask,
    ChronicleCurve LeftSplashMask, ChronicleCurve RightSplashMask)
{
    internal static ChronicleMotion Read(byte[] model)
    {
        var package = G4pkModelPackage.Read(model);
        var material = package.GetModelMember("win20_04", ".g4ma", "G4MA"u8).Span;
        var uv = package.GetModelMember("win20_04", ".g4tp", "G4TP"u8).Span;
        var alphas = new ChronicleCurve[3];
        for (int i = 0; i < alphas.Length; i++)
            alphas[i] = ReadCurve(material, $"_ma_blink_hexptn0{i + 1}_loop_01_mat_01", 19, isLoop: true);
        return new(alphas, ReadMask(uv, "hex"), ReadMask(uv, "icon_chronicle"),
            ReadMask(uv, "splash_l"), ReadMask(uv, "splash_r"));
    }

    private static ChronicleCurve ReadMask(ReadOnlySpan<byte> data, string name) =>
        ReadCurve(data, $"_ma_{name}_uv_in_mat_01", 11, isLoop: false);

    private static ChronicleCurve ReadCurve(ReadOnlySpan<byte> data, string name, byte type, bool isLoop)
    {
        try
        {
            int header = U16(data, 4);
            int headerWords = U16(data, 0x0a);
            int clipCount = U16(data, 0x20);
            int shift = data[0x36];
            if (header != 64 || headerWords * 4 != header || data[8] != 0 || shift > 4)
                throw InvalidCurve(name);

            int scales = (headerWords + U16(data, 0x28)) * 4;
            int hashes = (headerWords + U16(data, 0x2a)) * 4;
            int targetInfos = (headerWords + (U16(data, 0x24) << shift)) * 4;
            int channels = (headerWords + (U16(data, 0x26) << shift)) * 4;
            int keys = (headerWords + (U16(data, 0x30) << (shift * 2))) * 4;
            int values = (headerWords + (U16(data, 0x32) << (shift * 2))) * 4;
            uint hash = Crc32.HashToUInt32(Encoding.UTF8.GetBytes(name));
            for (int i = 0; i < clipCount; i++)
            {
                if (U32(data, hashes + i * 4) != hash) continue;
                int clip = header + i * 16;
                int start = U16(data, clip);
                int end = U16(data, clip + 2);
                int fps = data[clip + 9];
                if (U16(data, clip + 6) != 1 || end <= start || fps == 0)
                    throw InvalidCurve(name);
                int target = targetInfos + (U16(data, clip + 4) | data[clip + 10] << 16) * 8;
                int firstChannel = U16(data, target + 2) | data[target + 5] << 16;
                for (int j = 0; j < data[target + 4]; j++)
                {
                    int channel = channels + (firstChannel + j) * 20;
                    if (data[channel] != type) continue;
                    int stride = data[channel + 5];
                    int scaleOffset = scales + data[channel + 6] * 4;
                    if (data[channel + 1] != 2 || data[channel + 2] != 1 ||
                        data[channel + 4] != 1 || stride is not (1 or 2) || scaleOffset >= hashes)
                        throw InvalidCurve(name);
                    float scale = BitConverter.Int32BitsToSingle((int)U32(data, scaleOffset));
                    int count = checked((int)U32(data, channel + 16));
                    if (count < 2 || count > data.Length / 2 || !float.IsFinite(scale))
                        throw InvalidCurve(name);

                    int keyStart = checked(keys + (int)U32(data, channel + 8) * 2);
                    int valueStart = checked(values + (int)U32(data, channel + 12));
                    var samples = new (int Frame, float Value)[count];
                    for (int k = 0; k < count; k++)
                    {
                        int offset = checked(valueStart + k * stride);
                        float value = stride == 1 ? data[offset] / 256f : U16(data, offset) / 65536f;
                        int frame = U16(data, checked(keyStart + k * 2));
                        if (frame < start || frame > end || (k > 0 && frame < samples[k - 1].Frame))
                            throw InvalidCurve(name);
                        samples[k] = (frame, value * scale);
                    }

                    return new ChronicleCurve(start, end, fps, isLoop, samples);
                }
            }
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException(Translate("Ui.TheChronicleTrackExceedsTheMotionData", name), error);
        }

        throw InvalidCurve(name);
    }

    private static InvalidDataException InvalidCurve(string name) =>
        new(Translate("Ui.TheChronicleTrackIsMissingOrHas", name));

    private static ushort U16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

    private static uint U32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}

internal sealed record ChronicleCurve(int Start, int End, int Fps, bool IsLoop, (int Frame, float Value)[] Samples)
{
    internal double At(double seconds)
    {
        double advance = Math.Max(0, seconds) * Fps;
        double frame = Start + (IsLoop ? advance % (End - Start) : Math.Min(advance, End - Start));

        for (int i = 0; i < Samples.Length; i++)
        {
            var next = Samples[i];
            if (next.Frame <= frame) continue;
            if (i == 0) return next.Value;
            var prior = Samples[i - 1];
            return prior.Value + (next.Value - prior.Value) * (frame - prior.Frame) / (next.Frame - prior.Frame);
        }

        return Samples[^1].Value;
    }
}
