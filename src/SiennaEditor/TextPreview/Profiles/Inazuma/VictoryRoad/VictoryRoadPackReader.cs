using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using System.Text;
using CriFsV2Lib;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal static class VictoryRoadPackReader
{
    private const int MaximumAssetBytes = 100_000_000;
    private const uint MaskAtZero = 0x3452f431;
    private static readonly uint[] MaskByByte = BuildMaskTable();

    internal static Dictionary<string, byte[]> Read(string directory, IReadOnlySet<string> required, CancellationToken token)
    {
        var result = ReadMatching(directory, required.Contains, token);
        if (result.Count != required.Count)
            throw new InvalidDataException(Translate("Ui.ARequiredAssetIsAbsentFromThe"));
        return result;
    }

    internal static Dictionary<string, byte[]> ReadMatching(string directory, Func<string, bool> matches, CancellationToken token)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var decoder = new CriFsLib();
        foreach (string path in Directory.EnumerateFiles(directory, "*.cpk"))
        {
            ReadArchive(path, matches, result, decoder, token);
        }

        return result;
    }

    internal static Dictionary<string, byte[]> ReadRouted(string root, IReadOnlyDictionary<string, string> routes,
        CancellationToken token)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var decoder = new CriFsLib();
        foreach (var group in routes.GroupBy(route => route.Value, StringComparer.Ordinal))
        {
            string path = VictoryRoadCpkList.ResolvePath(root, group.Key);
            if (!File.Exists(path)) throw new InvalidDataException(Translate("Ui.ARegisteredGameResourceIsMissing"));
            var required = group.Select(route => route.Key).ToHashSet(StringComparer.Ordinal);
            ReadArchive(path, required.Contains, result, decoder, token);
        }
        if (result.Count != routes.Count)
            throw new InvalidDataException(Translate("Ui.ARegisteredGameResourceIsMissing"));
        return result;
    }

    private static void ReadArchive(string path, Func<string, bool> matches, Dictionary<string, byte[]> result,
        CriFsLib decoder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = new PackStream(path, token);
        Span<byte> header = stackalloc byte[4];
        if (source.Read(header) != header.Length || !header.SequenceEqual("CPK "u8)) return;
        source.Position = 0;
        using var archive = decoder.CreateCpkReader(source, true);
        foreach (var member in archive.GetFiles())
        {
            if (string.IsNullOrEmpty(member.FileName)) continue;
            string name = string.IsNullOrEmpty(member.Directory) ? member.FileName : member.Directory.TrimEnd('/') + "/" + member.FileName;
            if (!matches(name)) continue;
            token.ThrowIfCancellationRequested();
            if (member.ExtractSize is < 1 or > MaximumAssetBytes || member.FileSize is < 1 or > MaximumAssetBytes ||
                member.FileOffset < 0 || member.FileOffset > source.Length - member.FileSize)
                throw new InvalidDataException(Translate("Ui.ARequiredAssetIsMissingOrHas"));
            using var buffer = archive.ExtractFile(member);
            if (buffer.Span.Length != member.ExtractSize)
                throw new InvalidDataException(Translate("Ui.AGameAssetHasAnUnexpectedSize"));
            if (result.TryGetValue(name, out var prior))
            {
                if (!prior.AsSpan().SequenceEqual(buffer.Span))
                    throw new InvalidDataException(Translate("Ui.ConflictingSteamResources"));
            }
            else result.Add(name, buffer.Span.ToArray());
        }
    }

    private static uint[] BuildMaskTable()
    {
        // Bit contributions recovered from CRC32 filenames and known CPK magic in the PC archives.
        ReadOnlySpan<uint> basis =
        [
            0x5aaf5e70, 0xb202aac6, 0x665853fb, 0xcbace5c1, 0x9155d8f4, 0x22eef0b8, 0x12d5e643, 0x27f69be5,
            0x1ce060e9, 0x7890d483, 0xe060e907, 0x90d4831e, 0x60e90738, 0xd4831e24, 0xe9073818, 0x831e2435,
            0x40350a5d, 0x902f04aa, 0x350a5d10, 0x2f04aa24, 0x4d50026a, 0x8aa11581, 0x170f7874, 0x6813a2cf,
            0x8173458f, 0x13a2cf1a, 0x34489d47, 0x2cc42b8e, 0x489d470d, 0xc42b8e0b, 0x9d470d12, 0x2b8e0b31
        ];
        uint[] table = new uint[4 * 256];
        for (int position = 0; position < 4; position++)
        {
            int start = position * 256;
            for (int value = 1; value < 256; value++)
                table[start + value] = table[start + (value & (value - 1))] ^ basis[position * 8 + BitOperations.TrailingZeroCount(value)];
        }
        return table;
    }

    private static uint Mask(uint wordOffset, uint key)
    {
        uint input = wordOffset ^ key;
        return MaskAtZero ^ MaskByByte[(byte)input] ^ MaskByByte[256 + (byte)(input >> 8)]
            ^ MaskByByte[512 + (byte)(input >> 16)] ^ MaskByByte[768 + (byte)(input >> 24)];
    }

    internal static void Decode(Span<byte> buffer, long offset, uint key)
    {
        // The on-disk mask wraps at 4 GiB. CRI may read a partial word at either end.
        uint address = unchecked((uint)offset);
        int start = (int)(address & 3);
        if (start != 0 && !buffer.IsEmpty)
        {
            int prefix = Math.Min(4 - start, buffer.Length);
            uint mask = Mask(address & ~3u, key);
            for (int i = 0; i < prefix; i++)
                buffer[i] ^= (byte)(mask >> ((start + i) * 8));
            buffer = buffer[prefix..];
            address += (uint)prefix;
        }

        int wholeBytes = buffer.Length & ~3;
        for (int i = 0; i < wholeBytes; i += 4)
        {
            var word = buffer.Slice(i, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(word, BinaryPrimitives.ReadUInt32LittleEndian(word) ^ Mask(address + (uint)i, key));
        }

        if (wholeBytes != buffer.Length)
        {
            uint mask = Mask(address + (uint)wholeBytes, key);
            for (int i = wholeBytes; i < buffer.Length; i++)
                buffer[i] ^= (byte)(mask >> ((i - wholeBytes) * 8));
        }
    }

    private sealed class PackStream : Stream
    {
        private readonly FileStream source;
        private readonly CancellationToken token;
        private readonly uint? key;

        public PackStream(string path, CancellationToken token)
        {
            this.token = token;
            source = File.OpenRead(path);
            try
            {
                Span<byte> header = stackalloc byte[4];
                if (source.Read(header) == header.Length && !header.SequenceEqual("CPK "u8))
                    key = Crc32.HashToUInt32(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
                source.Position = 0;
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> destination)
        {
            token.ThrowIfCancellationRequested();
            long start = source.Position;
            int count = source.Read(destination);
            if (key is uint archiveKey) Decode(destination[..count], start, archiveKey);
            return count;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) source.Dispose();
            base.Dispose(disposing);
        }
    }
}
