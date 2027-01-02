using System.Text.Json;
using SiennaEditor.TextPreview.Profiles.Inazuma.VictoryRoad;

namespace SiennaEditor;

internal enum PreviewNameStyle { International, Japanese }

internal sealed record MatchAppearance(uint? Character, uint? Version, uint? Uniform, uint? Model,
    bool Keeper, bool Worn, bool Rival, int Expression = 0, int? MouthExpression = null, int FaceTexture = -1, bool HighQuality = true, string? HeadPackageCode = null);

internal sealed record PreviewDumpSettings(params string[] Folders)
{
    internal const int DefaultRenderFps = 60;
    internal const int MinimumRenderFps = 1;
    internal const int MaximumRenderFps = 240;
    public int RenderFps { get; init; } = DefaultRenderFps;
    public bool AlwaysOnTop { get; init; }
    public bool ShowGuides { get; init; }
    public bool FollowSpeaker { get; init; } = true;
    public MatchAppearance? Appearance { get; init; }
    public string? Speaker { get; init; }
    public PreviewNameStyle NameStyle { get; init; }

    private static string SettingsFile => Environment.GetEnvironmentVariable("SIENNA_TEXT_PREVIEW_SETTINGS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SiennaEditor", "dumps.json");

    public static PreviewDumpSettings Read()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return new();
            using var json = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return new();
            var root = json.RootElement;
            int fps = root.TryGetProperty(nameof(RenderFps), out var rate) && rate.ValueKind == JsonValueKind.Number &&
                rate.TryGetInt32(out int parsed) && parsed is >= MinimumRenderFps and <= MaximumRenderFps
                ? parsed : DefaultRenderFps;
            bool alwaysOnTop = root.TryGetProperty(nameof(AlwaysOnTop), out var top) && top.ValueKind == JsonValueKind.True;
            bool showGuides = root.TryGetProperty(nameof(ShowGuides), out var guides) && guides.ValueKind == JsonValueKind.True;
            bool followSpeaker = !root.TryGetProperty(nameof(FollowSpeaker), out var follow) || follow.ValueKind != JsonValueKind.False;
            string? speaker = root.TryGetProperty(nameof(Speaker), out var savedSpeaker) && savedSpeaker.ValueKind == JsonValueKind.String
                ? savedSpeaker.GetString() : null;
            var nameStyle = root.TryGetProperty(nameof(NameStyle), out var style) &&
                style.ValueKind == JsonValueKind.Number && style.TryGetInt32(out int savedStyle) &&
                savedStyle == (int)PreviewNameStyle.Japanese ? PreviewNameStyle.Japanese : PreviewNameStyle.International;
            MatchAppearance? appearance = null;
            if (root.TryGetProperty(nameof(Appearance), out var savedAppearance) && savedAppearance.ValueKind == JsonValueKind.Object)
                try { appearance = savedAppearance.Deserialize<MatchAppearance>(); }
                catch (JsonException error) { System.Diagnostics.Trace.WriteLine(error); }
            if (root.TryGetProperty(nameof(Folders), out var folders))
                return new(folders.Deserialize<string[]>() ?? []) { RenderFps = fps, AlwaysOnTop = alwaysOnTop, ShowGuides = showGuides, FollowSpeaker = followSpeaker, Appearance = appearance, Speaker = speaker, NameStyle = nameStyle };
            string[] legacy = new[] { "Dump", "Steam" }.Select(key =>
                root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null).OfType<string>().Where(path => path.Length > 0).ToArray();
            return new(legacy) { RenderFps = fps, AlwaysOnTop = alwaysOnTop, ShowGuides = showGuides, FollowSpeaker = followSpeaker, Appearance = appearance, Speaker = speaker, NameStyle = nameStyle };
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        string file = SettingsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public bool IsEmpty => Folders.Length == 0;
}

internal sealed class PreviewDump(PreviewDumpSettings settings)
{
    private readonly string? looseRoot = settings.Folders.Select(NormalizeDump).OfType<string>().FirstOrDefault();
    private readonly string? packedRoot = settings.Folders.Select(NormalizePacked).OfType<string>().FirstOrDefault();
    private bool UseRegisteredRoutes => packedRoot is not null &&
        (looseRoot is null || string.Equals(looseRoot, Path.Combine(packedRoot, "data"),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    public Dictionary<string, byte[]> ReadResources(IReadOnlyCollection<string> paths, string metrics, string atlas, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (UseRegisteredRoutes)
        {
            var resources = ReadRouted(paths.Select(path => path[..path.LastIndexOf('/')]), paths.Contains, token);
            if (resources.Count != paths.Count)
                throw new InvalidDataException(Translate("Ui.ARegisteredGameResourceIsMissing"));
            return resources;
        }
        var loose = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string relative in paths)
        {
            token.ThrowIfCancellationRequested();
            if (looseRoot is null) break;
            string path = Path.Combine(looseRoot, relative[5..]);
            if (File.Exists(path)) loose.Add(relative, File.ReadAllBytes(path));
        }

        var requiredFromPacks = paths.Where(path => !loose.ContainsKey(path)).ToHashSet(StringComparer.Ordinal);
        if (requiredFromPacks.Count == 0) return loose;
        if (packedRoot is null)
            throw new InvalidDataException(Translate("Ui.TheSelectedDumpIsMissingRequiredGame"));
        if (requiredFromPacks.Contains(metrics) || requiredFromPacks.Contains(atlas))
        {
            requiredFromPacks.Add(metrics);
            requiredFromPacks.Add(atlas);
        }

        foreach (var (path, data) in VictoryRoadPackReader.Read(Path.Combine(packedRoot, "data", "packs"), requiredFromPacks, token))
        {
            if (loose.TryGetValue(path, out var previouslyRead) && !data.AsSpan().SequenceEqual(previouslyRead))
                throw new InvalidDataException(Translate(path == atlas ? "Ui.TheDumpAndSteamFontAtlasDo" : "Ui.TheDumpAndSteamFontMetricsDo"));
            loose[path] = data;
        }

        return loose;
    }

    /// <summary>Checks resource names in the dump or index without reading model payloads.</summary>
    internal HashSet<string> ExistingResources(IReadOnlySet<string> paths, CancellationToken token)
    {
        if (paths.Count == 0) return [];
        // The index reader checks each prefix for each entry. Use their shared directory.
        string directory = paths.First()[..paths.First().LastIndexOf('/')];
        while (paths.Any(path => !path.StartsWith(directory + "/", StringComparison.Ordinal)))
        {
            int separator = directory.LastIndexOf('/');
            if (separator < 0) throw new ArgumentException("Resource paths must share a root.", nameof(paths));
            directory = directory[..separator];
        }
        if (UseRegisteredRoutes)
            return VictoryRoadCpkList.ReadRoutes(packedRoot!, [directory], paths.Contains, token).Keys.ToHashSet(StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (looseRoot is not null)
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(Path.Combine(looseRoot, path[5..]))) found.Add(path);
            }
        if (packedRoot is not null && found.Count != paths.Count)
            foreach (string path in VictoryRoadCpkList.ReadRoutes(packedRoot, [directory],
                path => paths.Contains(path) && !found.Contains(path), token).Keys)
                found.Add(path);
        return found;
    }

    /// <summary>Lists matching resource names without decoding their contents.</summary>
    internal string[] ListResources(string directory, Func<string, bool> matches, CancellationToken token, bool recursive = false)
    {
        if (UseRegisteredRoutes)
            return VictoryRoadCpkList.ReadRoutes(packedRoot!, [directory], matches, token).Keys.ToArray();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        if (looseRoot is not null)
        {
            string local = Path.Combine(looseRoot, directory[5..]);
            if (Directory.Exists(local))
                foreach (string file in Directory.EnumerateFiles(local, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    string path = directory + "/" + Path.GetRelativePath(local, file).Replace(Path.DirectorySeparatorChar, '/');
                    if (matches(path)) paths.Add(path);
                }
        }
        if (packedRoot is not null)
            foreach (string path in VictoryRoadCpkList.ReadRoutes(packedRoot, [directory], matches, token).Keys)
                paths.Add(path);
        return paths.ToArray();
    }

    /// <summary>Reads the files that exist, without failing when one is missing.</summary>
    internal Dictionary<string, byte[]> ReadAvailable(IReadOnlySet<string> paths, CancellationToken token)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string relative in paths)
        {
            token.ThrowIfCancellationRequested();
            if (looseRoot is null) break;
            string path = Path.Combine(looseRoot, relative[5..]);
            if (File.Exists(path)) files.Add(relative, File.ReadAllBytes(path));
        }
        if (packedRoot is null || files.Count == paths.Count) return files;
        foreach (var (path, data) in VictoryRoadPackReader.ReadMatching(Path.Combine(packedRoot, "data", "packs"),
            path => paths.Contains(path) && !files.ContainsKey(path), token))
            files.Add(path, data);
        return files;
    }

    internal bool HasNameSource
    {
        get
        {
            if (packedRoot is not null) return true;
            if (looseRoot is null) return false;
            string character = Path.Combine(looseRoot, "common", "gamedata", "character");
            try
            {
                return Directory.Exists(character) &&
                    Directory.EnumerateFiles(character, "chara_base_*.cfg.bin").Any() &&
                    Directory.EnumerateFiles(character, "chara_name_tag_*.cfg.bin").Any() &&
                    File.Exists(Path.Combine(looseRoot, "common", "text", "ja", "chara_text.cfg.bin"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine(error);
                return false;
            }
        }
    }

    internal Dictionary<string, byte[]> ReadMatchingResources(IEnumerable<string> directories,
        Func<string, bool> matches, Func<IEnumerable<string>, bool> complete, CancellationToken token)
    {
        if (UseRegisteredRoutes) return ReadRouted(directories, matches, token);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (looseRoot is not null)
        {
            foreach (string relative in directories)
            {
                string directory = Path.Combine(looseRoot, relative[5..]);
                if (!Directory.Exists(directory)) continue;
                foreach (string path in Directory.EnumerateFiles(directory, "*.cfg.bin"))
                {
                    token.ThrowIfCancellationRequested();
                    string key = relative + "/" + Path.GetFileName(path);
                    if (matches(key)) files.Add(key, File.ReadAllBytes(path));
                }
            }
        }

        return packedRoot is null || complete(files.Keys) ? files
            : VictoryRoadPackReader.ReadMatching(Path.Combine(packedRoot, "data", "packs"), matches, token);
    }

    private Dictionary<string, byte[]> ReadRouted(IEnumerable<string> directories, Func<string, bool> matches,
        CancellationToken token)
    {
        var routes = VictoryRoadCpkList.ReadRoutes(packedRoot!, directories, matches, token);
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var archives = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (resource, archive) in routes)
        {
            token.ThrowIfCancellationRequested();
            if (archive.Length != 0)
            {
                archives.Add(resource, archive);
                continue;
            }
            string path = VictoryRoadCpkList.ResolvePath(packedRoot!, resource);
            if (!File.Exists(path)) throw new InvalidDataException(Translate("Ui.ARegisteredGameResourceIsMissing"));
            result.Add(resource, File.ReadAllBytes(path));
        }
        foreach (var (resource, data) in VictoryRoadPackReader.ReadRouted(packedRoot!, archives, token))
            result.Add(resource, data);
        return result;
    }

    public static bool HasPackedAssets(string folder) => NormalizePacked(folder) is not null;

    private static string? NormalizePacked(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        string root = Path.GetFullPath(folder);
        if (File.Exists(Path.Combine(root, "data", "cpk_list.cfg.bin")) && Directory.Exists(Path.Combine(root, "data", "packs")))
            return root;
        if (File.Exists(Path.Combine(root, "cpk_list.cfg.bin")) && Directory.Exists(Path.Combine(root, "packs")))
            return Directory.GetParent(root)?.FullName;
        return null;
    }

    private static string? NormalizeDump(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
        static bool IsData(string path) => Directory.Exists(Path.Combine(path, "common"))
            && Directory.Exists(Path.Combine(path, "dx11"));
        string data = Path.Combine(directory, "data");
        if (IsData(data)) return Path.GetFullPath(data);
        return IsData(directory) ? Path.GetFullPath(directory) : null;
    }
}