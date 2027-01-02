using System.IO.Hashing;
using System.Text;
using System.Text.RegularExpressions;
using CFGBINManager;
using VictoryTool.Application.Text;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

internal sealed class VictoryRoadNames(
    Dictionary<uint, uint> characterTexts,
    Dictionary<uint, string> characterCodes,
    Dictionary<uint, (uint Character, uint Override)> tags,
    Dictionary<(uint Id, int Form), string> names,
    Dictionary<uint, uint> mapTags,
    Dictionary<(uint Id, int Form), string> maps,
    Dictionary<(uint Id, int Form), string> teams,
    Dictionary<uint, string> uniforms,
    Dictionary<string, uint> charactersByName,
    Dictionary<(uint Id, int Form), string> internationalNames,
    Dictionary<(uint Id, int Form), string> romanizedNames,
    bool japaneseNames)
{
    private const string CharacterDirectory = "data/common/gamedata/character";
    private const string MapDirectory = "data/common/gamedata/map";
    private const string ItemDirectory = "data/common/gamedata/item";
    private const string NamesFile = "chara_text.cfg.bin";
    private const string RomanizedNamesFile = "chara_text_roma.cfg.bin";
    private const string MapsFile = "map_text.cfg.bin";
    private const string TeamsFile = "team_text.cfg.bin";
    private const string ItemsFile = "item_text.cfg.bin";
    private const int FullName = 0;
    private const int FamilyName = 11;
    private const int GivenName = 12;

    private static readonly Regex EditorCharacterTag = new(@"<ID:([A-Za-z0-9_]+)>", RegexOptions.CultureInvariant);

    internal static StructureCatalog Structures => Catalog.Value;

    private static readonly Lazy<StructureCatalog> Catalog = new(() =>
    {
        using var stream = typeof(VictoryRoadNames).Assembly.GetManifestResourceStream("structure.cfg")
            ?? throw new InvalidDataException("The default structure catalog was not found.");
        using var reader = new StreamReader(stream);
        return StructureCatalog.Parse(reader.ReadToEnd()).ForProfile("VictoryRoad");
    });

    internal static VictoryRoadNames? Load(PreviewDumpSettings settings, string locale, CancellationToken token,
        string? romanizedLocale = null, string? searchLocale = null)
    {
        var source = new PreviewDump(settings);
        if (!source.HasNameSource) return null;
        string textDirectory = "data/common/text/" + locale;
        string namesPath = textDirectory + "/" + NamesFile;
        string mapsPath = textDirectory + "/" + MapsFile;
        string teamsPath = textDirectory + "/" + TeamsFile;
        string itemsPath = textDirectory + "/" + ItemsFile;
        var directories = new List<string> { CharacterDirectory, MapDirectory, textDirectory };
        string? romanizedPath = null;
        if (romanizedLocale is not null)
        {
            string romanizedDirectory = "data/common/text/" + romanizedLocale;
            if (romanizedDirectory != textDirectory) directories.Add(romanizedDirectory);
            romanizedPath = romanizedDirectory + "/" + RomanizedNamesFile;
        }
        bool readsUniforms = searchLocale is not null;
        if (readsUniforms) directories.Add(ItemDirectory);
        // A character can be written with its international or its Japanese name, in either alphabet.
        string[] searchPaths = searchLocale is null ? [] :
        [
            $"data/common/text/{searchLocale}/{NamesFile}", $"data/common/text/{searchLocale}/{RomanizedNamesFile}",
            $"data/common/text/ja/{NamesFile}"
        ];
        foreach (string path in searchPaths)
            if (path[..path.LastIndexOf('/')] is var directory && !directories.Contains(directory)) directories.Add(directory);
        var files = source.ReadMatchingResources(directories, Matches, Complete, token);
        if (!files.TryGetValue(namesPath, out var namesData) ||
            Latest(CharacterDirectory, "chara_base_") is not { } baseData ||
            Latest(CharacterDirectory, "chara_name_tag_") is not { } tagsData) return null;

        var characterTexts = new Dictionary<uint, uint>();
        var characterCodes = new Dictionary<uint, string>();
        foreach (var row in Decode(baseData).FindRows("CHARA_BASE_INFO"))
        {
            if (row.Values.Count < 4) continue;
            uint id = Id(row, 0);
            characterTexts.TryAdd(id, Id(row, 3));
            if (row.Values[1].Text is { Length: > 0 } code) characterCodes.TryAdd(id, code);
        }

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
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    // The localized table owns International names; the companion fills missing forms only.
                    if (locale == "ja") names[key] = text;
                    else names.TryAdd(key, text);
                }
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or
                InvalidOperationException or FormatException or OverflowException)
            {
                System.Diagnostics.Trace.WriteLine(error);
            }
        }
        var teams = files.TryGetValue(teamsPath, out var teamsData) ? ReadNames(teamsData) : [];
        var internationalNames = searchPaths.Length > 0 && files.TryGetValue(searchPaths[0], out var internationalData)
            ? ReadNames(internationalData) : names;
        var romanizedNames = searchPaths.Length > 1 && files.TryGetValue(searchPaths[1], out var romanizedDataForSearch)
            ? ReadNames(romanizedDataForSearch) : [];
        return new(characterTexts, characterCodes, tags, names, mapTags, maps, teams, ReadUniforms(), IndexNames(),
            internationalNames, romanizedNames, locale == "ja");

        // Uniforms are named by the item that gives them to a team.
        Dictionary<uint, string> ReadUniforms()
        {
            var result = new Dictionary<uint, string>();
            if (!files.TryGetValue(itemsPath, out var itemTexts) || Latest(ItemDirectory, "item_config_") is not { } items) return result;
            var itemNames = ReadNames(itemTexts);
            foreach (var row in Decode(items).FindRows("ITEM_FASHION_INFO"))
                if (row.Values.Count > 18 && Id(row, 18) is not 0 and var uniform &&
                    itemNames.TryGetValue((Id(row, 2), FullName), out string? name)) result.TryAdd(uniform, name);
            return result;
        }

        // Of those with the same name, a character with a tag is the one the game usually refers to.
        Dictionary<string, uint> IndexNames()
        {
            var index = new Dictionary<string, uint>(StringComparer.Ordinal);
            var tagged = tags.Values.Select(tag => tag.Item1).ToHashSet();
            var ordered = characterTexts.OrderByDescending(character => tagged.Contains(character.Key)).ToList();
            foreach (string path in searchPaths)
            {
                if (!files.TryGetValue(path, out var data)) continue;
                var texts = path == namesPath && romanizedPath is null ? names : ReadNames(data);
                foreach (var (character, text) in ordered)
                    if (texts.TryGetValue((text, FullName), out string? name) && SearchKey(name) is { Length: > 0 } key)
                        index.TryAdd(key, character);
            }
            return index;
        }

        bool Complete(IEnumerable<string> paths) => paths.Contains(namesPath, StringComparer.Ordinal) &&
            paths.Any(path => FileVersion(path, CharacterDirectory, "chara_base_") is not null) &&
            paths.Any(path => FileVersion(path, CharacterDirectory, "chara_name_tag_") is not null);

        bool Matches(string path) => path == namesPath || path == romanizedPath || path == mapsPath || path == teamsPath ||
            readsUniforms && (path == itemsPath || FileVersion(path, ItemDirectory, "item_config_") is not null) ||
            searchPaths.Contains(path) ||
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

    internal static Version? FileVersion(string path, string directory, string prefix)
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
                case GameTextLiteral literal:
                    result.Append(EditorCharacterTag.Replace(literal.Text, match =>
                        CharacterId(match.Groups[1].Value) is { } id ? FullNameOf(id) ?? match.Value : match.Value));
                    break;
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

    /// <summary>Japanese names keep the reading of their characters, as in "[雷門/らいもん]".</summary>
    private static string WithoutReadings(string name) => Regex.Replace(name, @"\[([^/\]]*)/[^\]]*\]", "$1");

    /// <summary>The name without accents, spaces, capital letters or the reading of its characters.</summary>
    private static string SearchKey(string name)
    {
        var result = new StringBuilder(name.Length);
        foreach (char letter in WithoutReadings(name).Normalize(NormalizationForm.FormD))
            if (letter is not (>= '\u0300' and <= '\u036f') && !char.IsWhiteSpace(letter)) result.Append(char.ToLowerInvariant(letter));
        return result.ToString();
    }

    internal string? Team(uint text) => teams.TryGetValue((text, FullName), out string? name) ? WithoutReadings(name) : null;

    internal string? Uniform(uint id) => uniforms.TryGetValue(id, out string? name) ? WithoutReadings(Expand(name)) : null;

    /// <summary>The character named by the first character tag in the text, or by the text itself.</summary>
    internal uint? Character(string text)
    {
        if (!text.Contains('<')) return charactersByName.TryGetValue(SearchKey(text), out uint character) ? character : null;
        foreach (var node in GameTextParser.Parse(text).Nodes)
        {
            if (node is GameTextCharacterReference reference && reference.Kind != CharacterReferenceKind.MapName &&
                tags.TryGetValue(TagId(reference.Tag), out var tag))
                return tag.Character;
            if (node is GameTextLiteral literal)
                foreach (Match match in EditorCharacterTag.Matches(literal.Text))
                    if (CharacterId(match.Groups[1].Value) is { } id) return id;
        }
        return null;
    }

    /// <summary>The characters with the same full name, starting with the given one.</summary>
    internal IReadOnlyList<uint> Namesakes(uint character)
    {
        if (FullNameOf(character) is not { } name) return [character];
        return [character, .. characterTexts.Keys.Where(other => other != character && FullNameOf(other) == name)];
    }

    internal sealed record CharacterChoice(uint Id, string? Code, string Name, string? International = null, string? Romaji = null);

    internal IEnumerable<CharacterChoice> Choices() =>
        characterTexts.Select(entry =>
        {
            string? international = internationalNames.GetValueOrDefault((entry.Value, FullName));
            string? romaji = romanizedNames.GetValueOrDefault((entry.Value, FullName));
            string display = japaneseNames ? romaji ?? international ?? FullNameOf(entry.Key) ?? ""
                : FullNameOf(entry.Key) ?? "";
            return new CharacterChoice(entry.Key, characterCodes.GetValueOrDefault(entry.Key), WithoutReadings(display),
                international is null ? null : WithoutReadings(international), romaji is null ? null : WithoutReadings(romaji));
        }).Where(choice => choice.Name.Length > 0);

    internal static bool MatchesChoice(CharacterChoice choice, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string key = SearchKey(query);
        return Matches(choice.Name) || Matches(choice.International) || Matches(choice.Romaji) ||
            choice.Code?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) == true ||
            choice.Id.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(query.Trim(), StringComparison.Ordinal) ||
            choice.Id.ToString("X8").Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);

        bool Matches(string? name) => name is not null && SearchKey(name).Contains(key, StringComparison.Ordinal);
    }

    private uint? CharacterId(string code)
    {
        uint id = TagId(code.ToLowerInvariant());
        return characterTexts.ContainsKey(id) ? id : null;
    }

    private string? FullNameOf(uint character) =>
        characterTexts.TryGetValue(character, out uint id) ? names.GetValueOrDefault((id, FullName)) : null;

    private static uint TagId(string tag) => Crc32.HashToUInt32(Encoding.ASCII.GetBytes(tag));

    private string? Resolve(GameTextCharacterReference reference)
    {
        if (reference.Tag.Any(character => !char.IsAscii(character))) return null;
        uint key = TagId(reference.Tag);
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
        "FLC" => japaneseNames ? FamilyName : GivenName,
        "FLA" => japaneseNames ? FamilyName : FullName,
        "FFC" => japaneseNames ? FullName : GivenName,
        "LFC" => japaneseNames ? FullName : FamilyName,
        "LAF" => japaneseNames ? GivenName : FamilyName,
        "FFS" => japaneseNames ? GivenName : FullName,
        _ => FullName
    };
}
