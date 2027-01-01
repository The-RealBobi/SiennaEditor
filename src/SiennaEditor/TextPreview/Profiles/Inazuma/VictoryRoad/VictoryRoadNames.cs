using System.IO.Hashing;
using System.Text;
using CFGBINManager;
using VictoryTool.Application.Text;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal sealed class VictoryRoadNames(
    Dictionary<uint, uint> characterTexts,
    Dictionary<uint, (uint Character, uint Override)> tags,
    Dictionary<(uint Id, int Form), string> names,
    Dictionary<uint, uint> mapTags,
    Dictionary<(uint Id, int Form), string> maps,
    bool japanese)
{
    private const string CharacterDirectory = "data/common/gamedata/character";
    private const string MapDirectory = "data/common/gamedata/map";
    private const string NamesFile = "chara_text.cfg.bin";
    private const string RomanizedNamesFile = "chara_text_roma.cfg.bin";
    private const string MapsFile = "map_text.cfg.bin";
    private const int FullName = 0;
    private const int FamilyName = 11;
    private const int GivenName = 12;

    private static readonly Lazy<StructureCatalog> Catalog = new(() =>
    {
        using var stream = typeof(VictoryRoadNames).Assembly.GetManifestResourceStream("structure.cfg")
            ?? throw new InvalidDataException("The default structure catalog was not found.");
        using var reader = new StreamReader(stream);
        return StructureCatalog.Parse(reader.ReadToEnd()).ForProfile("VictoryRoad");
    });

    internal static VictoryRoadNames? Load(PreviewDumpSettings settings, string locale, CancellationToken token,
        string? romanizedLocale = null)
    {
        var source = new PreviewDump(settings);
        if (!source.HasNameSource) return null;
        string textDirectory = "data/common/text/" + locale;
        string namesPath = textDirectory + "/" + NamesFile;
        string mapsPath = textDirectory + "/" + MapsFile;
        var directories = new List<string> { CharacterDirectory, MapDirectory, textDirectory };
        string? romanizedPath = null;
        if (romanizedLocale is not null)
        {
            string romanizedDirectory = "data/common/text/" + romanizedLocale;
            if (romanizedDirectory != textDirectory) directories.Add(romanizedDirectory);
            romanizedPath = romanizedDirectory + "/" + RomanizedNamesFile;
        }
        var files = source.ReadMatchingResources(directories, Matches, Complete, token);
        if (!files.TryGetValue(namesPath, out var namesData) ||
            Latest(CharacterDirectory, "chara_base_") is not { } baseData ||
            Latest(CharacterDirectory, "chara_name_tag_") is not { } tagsData) return null;

        var characterTexts = new Dictionary<uint, uint>();
        foreach (var row in Decode(baseData).FindRows("CHARA_BASE_INFO"))
            if (row.Values.Count >= 4) characterTexts.TryAdd(Id(row, 0), Id(row, 3));

        var tags = new Dictionary<uint, (uint, uint)>();
        foreach (var row in Decode(tagsData).GetList("m_charaNameTagConfigList").Rows)
            if (row.Values.Count >= 3) tags.TryAdd(Id(row, 0), (Id(row, 1), Id(row, 2)));

        var maps = new Dictionary<(uint, int), string>();
        var mapTags = new Dictionary<uint, uint>();
        if (files.TryGetValue(mapsPath, out var mapsData) && Latest(MapDirectory, "map_name_tag_") is { } mapTagData)
        {
            var mapList = Decode(mapTagData).Lists.FirstOrDefault(list => list.Name == "m_mapNameTagConfigList");
            if (mapList is not null)
            {
                maps = ReadNames(mapsData);
                foreach (var row in mapList.Rows)
                    if (row.Values.Count >= 2) mapTags.TryAdd(Id(row, 0), Id(row, 1));
            }
        }

        if (characterTexts.Count == 0 || tags.Count == 0) return null;
        var names = ReadNames(namesData);
        if (romanizedPath is not null && files.TryGetValue(romanizedPath, out var romanizedData))
        {
            try
            {
                foreach (var (key, text) in ReadNames(romanizedData))
                    if (!string.IsNullOrWhiteSpace(text)) names[key] = text;
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or
                InvalidOperationException or FormatException or OverflowException)
            {
                System.Diagnostics.Trace.WriteLine(error);
            }
        }
        return new(characterTexts, tags, names, mapTags, maps, locale == "ja");

        bool Complete(IEnumerable<string> paths) => paths.Contains(namesPath, StringComparer.Ordinal) &&
            paths.Any(path => FileVersion(path, CharacterDirectory, "chara_base_") is not null) &&
            paths.Any(path => FileVersion(path, CharacterDirectory, "chara_name_tag_") is not null);

        bool Matches(string path) => path == namesPath || path == romanizedPath || path == mapsPath ||
            FileVersion(path, CharacterDirectory, "chara_base_") is not null ||
            FileVersion(path, CharacterDirectory, "chara_name_tag_") is not null ||
            FileVersion(path, MapDirectory, "map_name_tag_") is not null;

        byte[]? Latest(string directory, string prefix) => files
            .Select(file => (Version: FileVersion(file.Key, directory, prefix), file.Value))
            .Where(file => file.Version is not null)
            .OrderByDescending(file => file.Version)
            .FirstOrDefault().Value;

        CfgDocument Decode(byte[] data)
        {
            token.ThrowIfCancellationRequested();
            return BinCodec.Read(data, Catalog.Value);
        }

        Dictionary<(uint, int), string> ReadNames(byte[] data)
        {
            var result = new Dictionary<(uint, int), string>();
            foreach (var row in Decode(data).FindRows("NOUN_INFO"))
            {
                if (row.Values.Count < 6 || row.Values[5] is not { Kind: ValueKind.String, Text: { Length: > 0 } text })
                    continue;
                int form = checked((int)row.Values[1].AsInt64());
                if (form is FullName or FamilyName or GivenName) result.TryAdd((Id(row, 0), form), text);
            }
            return result;
        }
    }

    private static Version? FileVersion(string path, string directory, string prefix)
    {
        string start = directory + "/" + prefix;
        return path.StartsWith(start, StringComparison.Ordinal) && path.EndsWith(".cfg.bin", StringComparison.Ordinal)
            && path.Length > start.Length + 8
            && Version.TryParse(path.AsSpan(start.Length, path.Length - start.Length - 8), out var version)
            ? version : null;
    }

    private static uint Id(CfgRow row, int field) => unchecked((uint)row.Values[field].AsInt64());

    internal string Expand(string text)
    {
        if (!text.Contains('<')) return text;
        var result = new StringBuilder(text.Length);
        foreach (var node in GameTextParser.Parse(text).Nodes)
        {
            switch (node)
            {
                case GameTextLiteral literal: result.Append(literal.Text); break;
                case GameTextLineBreak: result.Append('\n'); break;
                case GameTextRuby ruby:
                    result.Append('[').Append(ruby.BaseText).Append('/').Append(ruby.Reading).Append(']');
                    break;
                case GameTextCharacterReference reference:
                    result.Append(Resolve(reference) ?? reference.Source);
                    break;
            }
        }
        return result.ToString();
    }

    private string? Resolve(GameTextCharacterReference reference)
    {
        if (reference.Tag.Any(character => !char.IsAscii(character))) return null;
        uint key = Crc32.HashToUInt32(Encoding.ASCII.GetBytes(reference.Tag));
        if (reference.Kind == CharacterReferenceKind.MapName)
            return mapTags.TryGetValue(key, out uint map) ? maps.GetValueOrDefault((map, FullName)) : null;
        if (!tags.TryGetValue(key, out var tag)) return null;
        int form = NameForm(reference.Source);
        // The game does not fall back to another form for overrides, so the unresolved tag stays visible.
        if (tag.Override != 0) return names.GetValueOrDefault((tag.Override, form));
        return characterTexts.TryGetValue(tag.Character, out uint id)
            ? names.GetValueOrDefault((id, form)) ?? names.GetValueOrDefault((id, FullName))
            : null;
    }

    // Some prefixes use a different form with international and Japanese names.
    private int NameForm(string source) => source[1..source.IndexOf(':')] switch
    {
        "FST" => GivenName,
        "LST" => FamilyName,
        "FLC" => japanese ? FamilyName : GivenName,
        "FLA" => japanese ? FamilyName : FullName,
        "FFC" => japanese ? FullName : GivenName,
        "LFC" => japanese ? FullName : FamilyName,
        "LAF" => japanese ? GivenName : FamilyName,
        "FFS" => japanese ? GivenName : FullName,
        _ => FullName
    };
}
