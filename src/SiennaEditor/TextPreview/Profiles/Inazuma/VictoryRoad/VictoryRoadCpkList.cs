using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal static class VictoryRoadCpkList
{
    private const uint ItemHash = 0x36F346D3;
    private static readonly byte[] Key = Convert.FromHexString("99AD1240BAC70843E461279D535C86D21F331EBD211BDBB0F7F3FB2B34EA3556");
    private static readonly byte[] Iv = Convert.FromHexString("C1A1E44478F0FBEDF0E9828875425566");
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static Dictionary<string, string> ReadRoutes(string root, IEnumerable<string> directories,
        Func<string, bool> matches, CancellationToken token)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(root, "data", "cpk_list.cfg.bin"));
        byte[] payload;
        if (IsT2b(source)) payload = source;
        else
        {
            try
            {
                using var aes = Aes.Create();
                aes.Key = Key;
                payload = aes.DecryptCbc(source, Iv, PaddingMode.PKCS7);
            }
            catch (CryptographicException error)
            {
                throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"), error);
            }
        }

        if (!IsT2b(payload)) throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
        try { return Parse(payload, directories, matches, token); }
        catch (Exception error) when (error is ArgumentException or OverflowException or DecoderFallbackException)
        {
            throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"), error);
        }
    }

    internal static string ResolvePath(string root, string relative)
    {
        if (!relative.StartsWith("data/", StringComparison.Ordinal) || relative.Contains('\\') ||
            relative.Split('/').Any(part => part.Length == 0 || part == "." || part == ".." || part.Contains(':')))
            throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
        return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static bool IsT2b(ReadOnlySpan<byte> bytes) => bytes.Length >= 48 &&
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[^16..]) == 0x62327401 && bytes[^12] == 254 && bytes[^11] == 1;

    private static Dictionary<string, string> Parse(ReadOnlySpan<byte> bytes, IEnumerable<string> directories,
        Func<string, bool> matches, CancellationToken token)
    {
        int count = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        int stringsAt = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
        int stringsLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]));
        if (stringsAt < 16 || stringsAt > bytes.Length - 16 || stringsLength < 0 ||
            stringsLength > bytes.Length - 16 - stringsAt || count > (stringsAt - 16) / 8 ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[^10..]) != 1)
            throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));

        ReadOnlySpan<byte> pool = bytes.Slice(stringsAt, stringsLength);
        byte[][] prefixes = directories.Select(directory => Utf8.GetBytes(directory.TrimEnd('/') + "/")).ToArray();
        var routes = new Dictionary<string, string>(StringComparer.Ordinal);
        int cursor = 16;
        for (int row = 0; row < count; row++)
        {
            if ((row & 4095) == 0) token.ThrowIfCancellationRequested();
            if (cursor > stringsAt - 5) throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
            uint hash = BinaryPrimitives.ReadUInt32LittleEndian(bytes[cursor..]);
            int fields = bytes[cursor + 4];
            int typesAt = cursor + 5;
            int valuesAt = (typesAt + (fields + 3) / 4 + 3) & ~3;
            if (valuesAt > stringsAt - fields * 4)
                throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
            cursor = valuesAt + fields * 4;
            if (hash != ItemHash) continue;
            if (fields != 5 || bytes[typesAt] != 0 || (bytes[typesAt + 1] & 3) != 1)
                throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));

            ReadOnlySpan<byte> directory = PoolString(pool, BinaryPrimitives.ReadUInt32LittleEndian(bytes[valuesAt..]));
            bool selectedDirectory = false;
            foreach (byte[] prefix in prefixes)
            {
                if (!directory.StartsWith(prefix)) continue;
                selectedDirectory = true;
                break;
            }
            if (!selectedDirectory) continue;
            ReadOnlySpan<byte> name = PoolString(pool, BinaryPrimitives.ReadUInt32LittleEndian(bytes[(valuesAt + 4)..]));
            string path = Utf8.GetString(directory) + Utf8.GetString(name);
            if (!matches(path)) continue;
            _ = ResolvePath("", path);
            ReadOnlySpan<byte> archiveDirectory = PoolString(pool, BinaryPrimitives.ReadUInt32LittleEndian(bytes[(valuesAt + 8)..]));
            ReadOnlySpan<byte> archiveName = PoolString(pool, BinaryPrimitives.ReadUInt32LittleEndian(bytes[(valuesAt + 12)..]));
            string archive = archiveName.IsEmpty ? string.Empty : Utf8.GetString(archiveDirectory) + Utf8.GetString(archiveName);
            if (archive.Length != 0) _ = ResolvePath("", archive);
            if (!routes.TryAdd(path, archive))
                throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
        }

        if (((cursor + 15) & ~15) != stringsAt)
            throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
        return routes;
    }

    private static ReadOnlySpan<byte> PoolString(ReadOnlySpan<byte> pool, uint offset)
    {
        if (offset >= pool.Length) throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
        ReadOnlySpan<byte> remaining = pool[(int)offset..];
        int length = remaining.IndexOf((byte)0);
        if (length < 0) throw new InvalidDataException(Translate("Ui.CouldNotReadGameResourceList"));
        return remaining[..length];
    }
}
