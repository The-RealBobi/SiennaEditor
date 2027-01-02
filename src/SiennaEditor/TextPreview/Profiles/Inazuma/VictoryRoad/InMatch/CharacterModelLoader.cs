using System.Numerics;
using BCnEncoder.Decoder;
using CFGBINManager;
using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.Chronicle;
using VictoryTool.G4.Animations;
using VictoryTool.G4.Packages;
using VictoryTool.G4.Textures;

namespace SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad.InMatch;

/// <summary>The clothes of a uniform, which for some characters also change the head.</summary>
/// <param name="IsSecond">Whether the character wears the second uniform when the team wears the first.</param>
internal sealed record KitLook(uint Model, uint Uniform, bool HasWornCopy, bool IsSecond = false);

/// <summary>A uniform that a character wears.</summary>
/// <param name="Id">The uniform in the game tables, or 0 for clothes that are not one.</param>
/// <param name="Team">The text with the name of the team, or 0 when it is not known.</param>
/// <param name="Code">The name of the uniform in the game files, or null for the one in the character's own model.</param>
internal sealed record CharacterKit(uint Id, uint Team, string? Code, KitLook Fielder, KitLook Keeper)
{
    internal KitLook Look(bool keeper) => keeper ? Keeper : Fielder;
}

/// <summary>One of the looks of a character, such as the one from another season.</summary>
internal sealed record CharacterVersion(uint Character, IReadOnlyList<CharacterKit> Kits, int FirstKit, bool IsKeeper);

/// <summary>Finds and reads the 3D model that the game assigns to a character.</summary>
internal sealed class CharacterModelLoader(PreviewDumpSettings settings)
{
    private const string TableDirectory = "data/common/gamedata/character";
    private const string ModelRoot = "data/common/chr/";
    private const string TextureRoot = "data/dx11/chr/";
    private static readonly string[] Tables = ["chara_base_", "chara_model_", "chara_parts_"];
    private static readonly string[] KitTables = ["chara_param_", "belong_team_config_", "uniform_config_"];
    private const string SeriesTable = TableDirectory + "/chara_series_config.cfg.bin";
    private static readonly char[] Digits = [.. "0123456789"];
    private static readonly string[] Builds = ["c000101", "c000201", "c000301", "c000401"];

    // The four body animation banks contain this UI pose. The exact game-side
    // selection for the active talk window has not been confirmed.
    private const string PortraitPose = "UIポーズ1L";

    // The table of teams leaves out the uniform of Raimon in Ares, worn by the players from Remote Island.
    private const uint Raimon = 0xf01bb293;
    private const uint RemoteIslandRaimon = 0xf767237f;
    // Same fallback as the VictoryTool player-card preview when the game table has no override.
    private const uint DefaultSkinRgba = 0xffe4d0ff;
    private readonly PreviewDump dump = new(settings);
    private readonly Lock gate = new();
    private Catalog? catalog;
    private Dictionary<string, string?>? headPackages;

    private sealed record ModelInfo(uint Body, uint Clothes, string Head, string? HeadTexture, uint Skin, bool OpenCollar);
    private sealed record BodyInfo(string Definition, string Skin, int Type, int Build, int Size);
    private sealed record ClothesInfo(string? Model, string? Texture, int Shape, bool ReplacesSkin);
    private sealed record CharacterInfo(uint Model, uint Series, uint[] Teams);
    private sealed record SpecialKit(uint Fielder, uint Keeper, uint Model);
    private sealed record Catalog(Dictionary<uint, CharacterInfo> Characters, Dictionary<uint, ModelInfo> Models,
        Dictionary<uint, BodyInfo> Bodies, Dictionary<uint, (int Start, int Count)> ClothesRanges, Dictionary<uint, string> ClothesNames,
        List<ClothesInfo> Clothes, KitCatalog Kits);

    private sealed class KitCatalog
    {
        internal readonly HashSet<uint> Keepers = [];
        internal readonly Dictionary<uint, int> Series = [];
        internal readonly Dictionary<uint, (uint Name, uint[] Kits)> Teams = [];
        internal readonly Dictionary<uint, (uint Fielder, uint Keeper)> Uniforms = [];
        internal readonly Dictionary<uint, Dictionary<uint, SpecialKit>> Special = [];
        internal readonly Dictionary<uint, uint> TeamNames = [];
    }

    /// <summary>The different looks among some characters, in the same order.</summary>
    internal IReadOnlyList<CharacterVersion> Versions(IReadOnlyList<uint> characters, CancellationToken token)
    {
        if (ReadCatalog(token) is not { } tables) return [];
        var looks = new HashSet<(string, uint)>();
        var versions = new List<CharacterVersion>();
        foreach (uint id in characters)
        {
            if (!tables.Characters.TryGetValue(id, out var character) || !HasModel(tables, character.Model)) continue;
            bool isKeeper = tables.Kits.Keepers.Contains(id);
            var (kits, first) = Kits(tables, id, character, isKeeper);
            var look = kits[first].Look(isKeeper);
            if (looks.Add((tables.Models[look.Model].Head, look.Uniform))) versions.Add(new(id, kits, first, isKeeper));
        }
        return versions;
    }

    /// <summary>Characters whose default head model and geometry are present in the selected source.</summary>
    internal HashSet<uint> AvailableCharacters(IEnumerable<uint> characters, CancellationToken token)
    {
        if (ReadCatalog(token) is not { } tables) return [];
        var candidates = new Dictionary<uint, (string Model, string Package, string Geometry)>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (uint id in characters)
        {
            token.ThrowIfCancellationRequested();
            if (!tables.Characters.TryGetValue(id, out var character) ||
                !tables.Models.TryGetValue(character.Model, out var model) ||
                !tables.Bodies.ContainsKey(model.Body) || string.IsNullOrWhiteSpace(model.Head)) continue;
            string head = ModelRoot + model.Head;
            string package = ModelRoot + Path.ChangeExtension(model.Head, ".g4pkm");
            string geometry = ModelRoot + Path.ChangeExtension(model.Head, ".g4mg");
            candidates[id] = (head, package, geometry);
            paths.Add(head);
            paths.Add(package);
            paths.Add(geometry);
        }
        var existing = dump.ExistingResources(paths, token);
        return candidates.Where(entry => (existing.Contains(entry.Value.Model) || existing.Contains(entry.Value.Package)) && existing.Contains(entry.Value.Geometry))
            .Select(entry => entry.Key).ToHashSet();
    }

    /// <summary>Resolves an explicitly selected face package by its exact asset code.</summary>
    internal string? ResolveHeadPackage(string code, CancellationToken token)
    {
        if (code.Length is < 1 or > 64 || !code.All(char.IsAsciiLetterOrDigit)) return null;
        lock (gate)
        {
            if (headPackages is null)
            {
                var packages = dump.ListResources(ModelRoot + "_face", path =>
                    path.EndsWith(".g4pkm", StringComparison.OrdinalIgnoreCase), token, recursive: true);
                headPackages = packages.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key!, group => group.Count() == 1 ? group.First() : null, StringComparer.OrdinalIgnoreCase);
            }
            if (!headPackages.TryGetValue(code, out string? package) || package is null) return null;
            string relative = Path.ChangeExtension(package[ModelRoot.Length..], null);
            string geometry = ModelRoot + relative + ".g4mg";
            string texture = TextureRoot + relative + ".g4tx";
            var resources = dump.ExistingResources(new HashSet<string> { geometry, texture }, token);
            return resources.Contains(geometry) && resources.Contains(texture) ? relative + ".g4md" : null;
        }
    }

    private static bool HasModel(Catalog tables, uint model) =>
        tables.Models.TryGetValue(model, out var info) && tables.Bodies.ContainsKey(info.Body);

    private static (List<CharacterKit> Kits, int First) Kits(Catalog tables, uint id, CharacterInfo character, bool isKeeper)
    {
        var data = tables.Kits;
        bool browsingAll = false;
        var availableLooks = new HashSet<(uint Uniform, uint Model)>();
        var knownUniforms = data.Uniforms.GroupBy(entry => entry.Value).ToDictionary(group => group.Key, group => group.First().Key);
        uint own = tables.Models[character.Model].Clothes;
        var special = data.Special.GetValueOrDefault(id);
        var kits = new List<CharacterKit>();
        var teams = character.Teams.Where(data.Teams.ContainsKey).Select(team => (Id: team, Info: data.Teams[team])).ToList();

        // The first seasons, GO, Ares and Orion, and Victory Road have their own uniform for each team.
        int era = data.Series.GetValueOrDefault(character.Series) switch { <= 3 => 0, <= 6 => 1, <= 8 => 2, _ => 3 };
        foreach (var team in teams) Add(team.Info.Kits[era], team.Info.Name);
        int first = kits.FindIndex(kit => kit.Look(isKeeper) is var look && look.Uniform == own && look.Model == character.Model);
        if (first < 0)
        {
            first = 0;
            // Many models wear the uniform of Raimon only because something has to be there.
            if (kits.Count == 0 || !data.TeamNames.ContainsKey(own))
            {
                var look = new KitLook(character.Model, own, WornClothes(tables, own) is not null);
                var (kit, uniforms) = data.Uniforms.FirstOrDefault(kit => kit.Value.Fielder == own || kit.Value.Keeper == own);
                kits.Insert(0, kit == 0 ? new(0, data.TeamNames.GetValueOrDefault(own), null, look, look)
                    : new(kit, data.TeamNames.GetValueOrDefault(own), null,
                        uniforms.Fielder == own ? look : Look(uniforms.Fielder, character.Model) ?? look,
                        uniforms.Keeper == own ? look : Look(uniforms.Keeper, character.Model) ?? look));
            }
        }
        // Some matches bring together players from different seasons, with the uniform of one of them.
        foreach (var team in teams)
        {
            if (team.Id == Raimon) Add(RemoteIslandRaimon, team.Info.Name);
            foreach (uint kit in team.Info.Kits) Add(kit, team.Info.Name);
        }
        foreach (uint kit in special?.Keys.ToArray() ?? []) Add(kit, 0);
        foreach (var existing in kits) availableLooks.Add((existing.Look(isKeeper).Uniform, existing.Look(isKeeper).Model));
        browsingAll = true;
        foreach (uint available in data.Uniforms.Keys) Add(available, 0);
        var usedUniforms = kits.SelectMany(entry => new[] { entry.Fielder.Uniform, entry.Keeper.Uniform }).ToHashSet();
        foreach (var (uniform, code) in tables.ClothesNames)
        {
            if (code.EndsWith("_50", StringComparison.Ordinal) || code.EndsWith("_60", StringComparison.Ordinal) ||
                Look(uniform, character.Model) is not { } look ||
                !usedUniforms.Add(uniform)) continue;
            kits.Add(new(0, data.TeamNames.GetValueOrDefault(uniform), code, look, look));
        }
        return (kits, first);

        void Add(uint kit, uint team)
        {
            if (!data.Uniforms.TryGetValue(kit, out var uniforms)) return;
            var change = special?.GetValueOrDefault(kit);
            uint model = change is { Model: not 0 } && HasModel(tables, change.Model) ? change.Model : character.Model;
            var fielder = Changed(uniforms.Fielder, change?.Fielder ?? 0, model);
            var keeper = Changed(uniforms.Keeper, change?.Keeper ?? 0, model);
            if ((isKeeper ? keeper : fielder) is not { } look) return;
            string code = tables.ClothesNames[look.Uniform];
            // Outside the character's teams, away and worn copies would only repeat the same uniforms.
            if (team == 0 && !look.IsSecond && (code.EndsWith("_20", StringComparison.Ordinal) || code.EndsWith("_50", StringComparison.Ordinal) ||
                code.EndsWith("_60", StringComparison.Ordinal))) return;
            if (!availableLooks.Add((look.Uniform, look.Model))) return;
            // Copies of a uniform for one moment of the story are named by the original, which comes first.
            uint original = knownUniforms[uniforms];
            kits.Add(new(original, team != 0 ? team : data.TeamNames.GetValueOrDefault(isKeeper ? uniforms.Keeper : uniforms.Fielder), code, fielder ?? look, keeper ?? look));
        }

        KitLook? Changed(uint uniform, uint change, uint model)
        {
            if (change == 0 || change == uniform) return Look(uniform, model);
            return Look(change, model) is not { } look ? null : look with
            {
                IsSecond = tables.ClothesNames[change].EndsWith("_20", StringComparison.Ordinal) &&
                    tables.ClothesNames.GetValueOrDefault(uniform)?.EndsWith("_10", StringComparison.Ordinal) == true
            };
        }

        KitLook? Look(uint uniform, uint model)
        {
            if (!tables.ClothesNames.ContainsKey(uniform) || !tables.ClothesRanges.TryGetValue(uniform, out var range) ||
                range.Start < 0 || range.Count <= 0 || range.Start > tables.Clothes.Count - range.Count) return null;
            if (!browsingAll) return new(model, uniform, WornClothes(tables, uniform) is not null);
            var body = tables.Bodies[tables.Models[model].Body];
            for (int index = range.Start; index < range.Start + range.Count; index++)
                if (tables.Clothes[index] is { Model: not null } clothes && clothes.Shape == body.Type)
                    return new(model, uniform, WornClothes(tables, uniform) is not null);
            return null;
        }
    }

    /// <summary>A few uniforms, "u010151_10" and "u010151_20", have worn copies: "u010151_50" and "u010151_60".</summary>
    private static uint? WornClothes(Catalog tables, uint clothes)
    {
        if (!tables.ClothesNames.TryGetValue(clothes, out string? name)) return null;
        string? worn = name.EndsWith("_10", StringComparison.Ordinal) ? name[..^2] + "50"
            : name.EndsWith("_20", StringComparison.Ordinal) ? name[..^2] + "60" : null;
        return worn is not null && CharacterPose.Key(worn) is var key && tables.ClothesRanges.ContainsKey(key) ? key : null;
    }

    internal async Task<CharacterModel?> Load(KitLook look, bool worn, CancellationToken token, int faceTexture = -1, bool highQuality = true, string? headPackageCode = null)
    {
        var tables = ReadCatalog(token);
        if (tables is null || !tables.Models.TryGetValue(look.Model, out var info) || !tables.Bodies.TryGetValue(info.Body, out var body))
            return null;

        ClothesInfo? clothes = null;
        string? clothesTexture = null;
        uint uniform = (worn ? WornClothes(tables, look.Uniform) : null) ?? look.Uniform;
        if (tables.ClothesRanges.TryGetValue(uniform, out var range) && range.Start >= 0 && range.Count > 0 &&
            range.Start + range.Count <= tables.Clothes.Count)
        {
            var options = tables.Clothes.GetRange(range.Start, range.Count);
            clothes = options.FirstOrDefault(option => option.Shape == body.Type) ??
                options.FirstOrDefault(option => option.Shape == body.Size) ?? options[0];
            // Body shapes share the texture named by the first row.
            clothesTexture = clothes.Texture ?? options[0].Texture;
        }

        string headModel = info.Head;
        bool customHead = !string.IsNullOrEmpty(headPackageCode);
        if (customHead)
        {
            if (ResolveHeadPackage(headPackageCode!, token) is not { } selected) return null;
            headModel = selected;
        }
        var sources = new List<(string Model, string? Texture, Vector3? Skin, bool IsHead)>
        {
            (headModel, customHead ? Path.ChangeExtension(headModel, ".g4tx") : info.HeadTexture ?? Path.ChangeExtension(headModel, ".g4tx"), null, true)
        };
        string headTexture = sources[0].Texture!;
        string texturePath = TextureRoot + headTexture;
        int separator = texturePath.LastIndexOf('/');
        string directory = texturePath[..separator];
        string stem = Path.GetFileNameWithoutExtension(texturePath);
        var variants = new SortedSet<int> { -1 };
        foreach (string path in dump.ListResources(directory, path =>
            path.StartsWith(directory + "/" + stem + "_", StringComparison.Ordinal) &&
            path.EndsWith(".g4tx", StringComparison.OrdinalIgnoreCase), token))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length == stem.Length + 3 && int.TryParse(name.AsSpan(stem.Length + 1), out int number))
                variants.Add(number);
        }
        if (faceTexture >= 0 && variants.Contains(faceTexture))
            sources[0] = (headModel, Path.ChangeExtension(headTexture, null) + $"_{faceTexture:D2}.g4tx", null, true);
        if (clothes?.Model is { } clothesModel && clothesTexture is not null)
            sources.Add((clothesModel, clothesTexture, null, false));
        if (clothes?.ReplacesSkin != true)
        {
            uint rgba = info.Skin;
            if (rgba == 0)
                rgba = tables.Models.Values.FirstOrDefault(other =>
                    other.Skin != 0 && string.Equals(other.Head, info.Head, StringComparison.OrdinalIgnoreCase))?.Skin
                    ?? DefaultSkinRgba;
            var skin = new Vector3(rgba >> 24, rgba >> 16 & 255, rgba >> 8 & 255) / 255;
            sources.Add((body.Skin, null, skin, false));
        }

        // Most characters share one of four skeletons; the rest name their own in the body definition.
        string? build = body.Build switch
        {
            0 or 4 => Builds[0],
            1 or 5 => Builds[1],
            2 or 6 => Builds[2],
            3 or 7 => Builds[3],
            _ => null
        };
        if (build is null) return null;
        string skeletonPath = $"{ModelRoot}{build}/{build}.g4sk";
        if (dump.ReadAvailable(new HashSet<string> { ModelRoot + body.Definition }, token).Values.FirstOrDefault() is { } definition &&
            BinCodec.Read(definition, VictoryRoadNames.Structures).FindRows("SETUP_PARAM")
                .FirstOrDefault(row => row.Values.Count > 1 && Text(row, 0) == "Skeleton") is { } skeletonRow &&
            Text(skeletonRow, 1) is { } ownSkeleton)
            skeletonPath = "data/" + ownSkeleton;
        // A body definition can name a different skeleton from the build hint.
        // Use the animation bank belonging to that skeleton when it is a standard rig.
        string? skeletonBuild = Builds.FirstOrDefault(candidate =>
            skeletonPath == $"{ModelRoot}{candidate}/{candidate}.g4sk");
        build = skeletonBuild ?? build;
        string animationsPath = $"{ModelRoot}{build}/{build}_p010.g4pk";
        var paths = new HashSet<string>(StringComparer.Ordinal) { skeletonPath, animationsPath };
        foreach (var source in sources)
        {
            paths.Add(ModelRoot + source.Model);
            paths.Add(ModelRoot + Path.ChangeExtension(source.Model, ".g4pkm"));
            paths.Add(ModelRoot + Path.ChangeExtension(source.Model, ".g4mg"));
            if (source.IsHead) paths.Add(ModelRoot + Path.ChangeExtension(source.Model, ".g4sk"));
            if (source.Texture is not null) paths.Add(TextureRoot + source.Texture);
        }
        var files = dump.ReadAvailable(paths, token);
        if (!files.TryGetValue(skeletonPath, out var skeleton) || !files.TryGetValue(animationsPath, out var animations) ||
            CharacterPose.Read(skeleton, animations, PortraitPose) is not { } pose)
            return null;

        bool hasPackage = files.ContainsKey(ModelRoot + Path.ChangeExtension(headModel, ".g4pkm"));
        bool hasStandard = files.ContainsKey(ModelRoot + headModel);
        bool usePackage = hasPackage && (customHead || highQuality || !hasStandard);
        var decoder = new BcDecoder();
        var parts = new List<CharacterPart>();
        foreach (var source in sources)
        {
            string packagePath = ModelRoot + Path.ChangeExtension(source.Model, ".g4pkm");
            bool usePackedSource = files.ContainsKey(packagePath) && ((source.IsHead && usePackage) ||
                !files.ContainsKey(ModelRoot + source.Model));
            ReadOnlyMemory<byte> model;
            CharacterPose sourcePose = pose;
            byte[]? headSkeleton = null;
            if (usePackedSource)
            {
                var package = G4pkModelPackage.Read(files[packagePath]);
                string modelStem = Path.GetFileNameWithoutExtension(source.Model);
                model = package.GetModelMember(modelStem, ".g4md", "G4MD"u8);
                if (source.IsHead)
                {
                    headSkeleton = package.GetModelMember(modelStem, ".g4sk", "G4SK"u8).ToArray();
                }
            }
            else if (files.TryGetValue(ModelRoot + source.Model, out var looseModel)) model = looseModel;
            else
            {
                if (source.IsHead) return null;
                continue;
            }
            if (!files.TryGetValue(ModelRoot + Path.ChangeExtension(source.Model, ".g4mg"), out var geometry))
            {
                if (source.IsHead) return null;
                continue;
            }

            var meshes = G4CharacterMeshReader.Read(model.ToArray(), geometry);
            if (source.IsHead)
            {
                if (headSkeleton is null && files.TryGetValue(ModelRoot + Path.ChangeExtension(source.Model, ".g4sk"), out var looseSkeleton))
                    headSkeleton = looseSkeleton;
                // The descriptor's joint palette must belong to the skeleton used to pose it.
                // A shared filename prefix is not evidence that two characters share a rig.
                var rig = headSkeleton ?? skeleton;
                var jointNames = G4skSkeletonReader.Read(rig).Nodes.Select(node => CharacterPose.Key(node.Name)).ToHashSet();
                if (meshes.Any(mesh => mesh.Joints.Any(joint => !jointNames.Contains(joint)))) return null;
                var headPose = CharacterPose.Read(rig, animations, PortraitPose);
                if (headPose is null)
                {
                    var bodyJoints = G4skSkeletonReader.Read(skeleton).Nodes.Select(node => CharacterPose.Key(node.Name)).ToHashSet();
                    if (meshes.Any(mesh => mesh.Joints.Any(joint => !bodyJoints.Contains(joint)))) return null;
                }
                else sourcePose = headPose;
            }

            var textures = files.TryGetValue(TextureRoot + source.Texture, out var textureData)
                ? G4TxDocument.Read(textureData.AsSpan()).Textures : [];
            var decoded = new Dictionary<G4TextureEntry, CharacterTexture>();
            foreach (var mesh in meshes)
            {
                token.ThrowIfCancellationRequested();
                // Uniforms have the folded and the raised collar; each character wears one.
                if (mesh.Name == (info.OpenCollar ? "collar_10" : "collar_11")) continue;
                parts.Add(new(sourcePose.Apply(mesh, source.IsHead ? "c_head_1_0" : "c_c_1_1"), new(await Texture(""), await Texture("oc"), await Texture("sp"), await Texture("spm")),
                    source.Skin));

                async Task<CharacterTexture?> Texture(string kind)
                {
                    if (FindTexture(textures, mesh, kind) is not { } entry) return null;
                    if (decoded.TryGetValue(entry, out var texture)) return texture;
                    var pixels = await VictoryRoadPreviewTextures.DecodeDds(decoder, entry, token);
                    decoded.Add(entry, texture = new(pixels.Width, pixels.Height, pixels.BgraPixels));
                    return texture;
                }
            }
        }
        return new(parts, body.Type, [.. variants], hasPackage, hasStandard, usePackage);
    }

    /// <summary>The color texture is "name_20" and the others add their kind, as in "name_20oc".</summary>
    private static G4TextureEntry? FindTexture(IReadOnlyList<G4TextureEntry> textures, CharacterMesh mesh, string kind)
    {
        var listed = textures.Where(texture => mesh.Textures.Contains(CharacterPose.Key(texture.Name))).ToList();
        if (listed.Count > 0)
            return listed.FirstOrDefault(texture => texture.Name[(texture.Name.LastIndexOf('_') + 1)..].TrimStart(Digits) == kind);

        // Without a listed texture, material "name_20M" takes the one with its number.
        string material = mesh.Material;
        string name = (material.EndsWith('M') ? material[..^1] : material) + kind;
        string suffix = name.LastIndexOf('_') is >= 0 and var at ? name[at..] : name;
        return textures.FirstOrDefault(texture => texture.Name == name) ??
            textures.FirstOrDefault(texture => texture.Name.EndsWith(suffix, StringComparison.Ordinal));
    }

    private Catalog? ReadCatalog(CancellationToken token)
    {
        lock (gate)
        {
            if (catalog is not null) return catalog;
            var files = dump.ReadMatchingResources([TableDirectory],
                path => path == SeriesTable ||
                    Tables.Concat(KitTables).Any(prefix => VictoryRoadNames.FileVersion(path, TableDirectory, prefix) is not null),
                paths => Tables.Concat(KitTables).All(prefix => paths.Any(path => VictoryRoadNames.FileVersion(path, TableDirectory, prefix) is not null)),
                token);
            if (Latest("chara_base_") is not { } characters || Latest("chara_model_") is not { } models ||
                Latest("chara_parts_") is not { } parts) return null;

            var ids = new Dictionary<uint, CharacterInfo>();
            foreach (var row in characters.FindRows("CHARA_BASE_INFO"))
                if (row.Values.Count >= 7) ids.TryAdd(Id(row, 0), row.Values.Count < 19 ? new(Id(row, 6), 0, [])
                    : new(Id(row, 6), Id(row, 15), [Id(row, 16), Id(row, 17), Id(row, 18)]));

            var modelRows = new Dictionary<uint, ModelInfo>();
            foreach (var row in models.FindRows("CHARA_MODEL_INFO"))
                if (row.Values.Count >= 17 && Text(row, 10) is { } head)
                    modelRows.TryAdd(Id(row, 0), new(Id(row, 4), Id(row, 5), head, Text(row, 11), Id(row, 16), Id(row, 12) != 0));

            var bodies = new Dictionary<uint, BodyInfo>();
            foreach (var row in models.FindRows("CHARA_BODY_INFO"))
            {
                if (row.Values.Count < 7 || Text(row, 1) is not { } definition || Text(row, 2) is not { } skin) continue;
                bodies.TryAdd(Id(row, 0), new(definition, skin, (int)Id(row, 4), (int)Id(row, 5), (int)Id(row, 6)));
            }

            var clothes = parts.FindRows("CHARA_PARTS_CLOTHES_INFO").Select(row =>
                new ClothesInfo(Text(row, 0), Text(row, 1), (int)Id(row, 2), Id(row, 16) != 0)).ToList();
            var ranges = new Dictionary<uint, (int, int)>();
            var clothesNames = new Dictionary<uint, string>();
            foreach (var (model, reference) in parts.FindRows("CHARA_PARTS_CLOTHES_MODEL")
                .Zip(parts.FindRows("CHARA_PARTS_CLOTHES_MODEL_REF_INFO")))
            {
                ranges.TryAdd(Id(model, 0), ((int)Id(reference, 0), (int)Id(reference, 1)));
                if (model.Values.Count > 1 && Text(model, 1) is { } name) clothesNames.TryAdd(Id(model, 0), name);
            }
            return catalog = new(ids, modelRows, bodies, ranges, clothesNames, clothes, ReadKits());

            KitCatalog ReadKits()
            {
                var kits = new KitCatalog();
                if (Latest("chara_param_") is not { } abilities || Latest("belong_team_config_") is not { } teams ||
                    Latest("uniform_config_") is not { } uniforms) return kits;

                const int keeper = 1;
                foreach (var row in abilities.FindRows("CHARA_PARAM_INFO"))
                    if (row.Values.Count > 3 && Id(row, 3) == keeper) kits.Keepers.Add(Id(row, 1));
                if (files.TryGetValue(SeriesTable, out var seriesData))
                    foreach (var row in BinCodec.Read(seriesData, VictoryRoadNames.Structures).GetList("m_charaSeriesInfoList").Rows)
                        kits.Series.TryAdd(Id(row, 0), (int)Id(row, 1));

                var models = uniforms.GetList("m_UniformModelInfoList").Rows;
                foreach (var row in uniforms.GetList("m_UniformInfoList").Rows)
                    if (Range(row, 1, models.Count) is { Count: > 0 } range)
                        kits.Uniforms.TryAdd(Id(row, 0), (Id(models[range.Start], 0), Id(models[range.Start], 1)));

                var specialModels = uniforms.GetList("m_UniformExModelInfoList").Rows;
                var specialKits = uniforms.GetList("m_UniformExInfoList").Rows;
                int modelField = specialModels.Count == 0 ? -1 : specialModels[0].FieldNames.ToList().IndexOf("charaModelIdCrc");
                foreach (var row in uniforms.GetList("m_CharaUniformExInfoList").Rows)
                {
                    if (modelField < 0 || Range(row, 1, specialKits.Count) is not { } range) continue;
                    var special = new Dictionary<uint, SpecialKit>();
                    foreach (var kit in specialKits.Skip(range.Start).Take(range.Count))
                        // Field 1 is the moment of the story when the change applies, if it is not permanent.
                        if (Id(kit, 1) == 0 && Range(kit, 2, specialModels.Count) is { Count: > 0 } change)
                            special.TryAdd(Id(kit, 0), new(Id(specialModels[change.Start], 0), Id(specialModels[change.Start], 1),
                                Id(specialModels[change.Start], modelField)));
                    kits.Special.TryAdd(Id(row, 0), special);
                }

                string[] eras = ["teamKit_IE", "teamKit_GO", "teamKit_AREORI", "teamKit_V"];
                foreach (var row in teams.GetList("m_belongTeamInfoList").Rows)
                {
                    var fields = row.FieldNames.ToList();
                    kits.Teams.TryAdd(Id(row, 0), (Id(row, fields.IndexOf("teamNameTextId")), [.. eras.Select(era => Id(row, fields.IndexOf(era)))]));
                }
                // Several teams share a uniform, as the squads of a national team do; the largest one names it.
                var members = ids.Values.SelectMany(character => character.Teams).CountBy(team => team).ToDictionary();
                foreach (var (_, team) in kits.Teams.OrderByDescending(team => members.GetValueOrDefault(team.Key)))
                {
                    foreach (uint kit in team.Kits)
                    {
                        if (!kits.Uniforms.TryGetValue(kit, out var uniform)) continue;
                        if (uniform.Fielder != 0) kits.TeamNames.TryAdd(uniform.Fielder, team.Name);
                        if (uniform.Keeper != 0) kits.TeamNames.TryAdd(uniform.Keeper, team.Name);
                    }
                }
                return kits;
            }

            CfgDocument? Latest(string prefix) => files
                .Select(file => (Version: VictoryRoadNames.FileVersion(file.Key, TableDirectory, prefix), file.Value))
                .Where(file => file.Version is not null)
                .OrderByDescending(file => file.Version)
                .FirstOrDefault().Value is { } data ? BinCodec.Read(data, VictoryRoadNames.Structures) : null;
        }
    }

    /// <summary>Rows of another list, kept as how many there are and where they start.</summary>
    private static (int Start, int Count)? Range(CfgRow row, int field, int total)
    {
        uint bits = (uint)row.Values[field].Bits;
        int start = (int)(bits & 0xffff), count = (int)(bits >> 16);
        return start + count <= total ? (start, count) : null;
    }

    private static uint Id(CfgRow row, int field) =>
        row.Values[field].Kind == ValueKind.String ? 0 : unchecked((uint)row.Values[field].AsInt64());

    private static string? Text(CfgRow row, int field) =>
        row.Values[field] is { Kind: ValueKind.String, Text: { Length: > 0 } text } ? text : null;
}
