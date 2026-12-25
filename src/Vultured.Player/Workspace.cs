using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Silk.NET.Input;

namespace Vultured.Player;

internal sealed record BuildSettings(string? Name = null, string Version = "1.0.0", string? Icon = null,
    string Configuration = "Release", string? Runtime = null, string[]? Scenes = null, string[]? ExtraAssets = null, string[]? Additive = null,
    string? Company = null, string? BundleId = null, string? Copyright = null, string? Description = null, string? Splash = null,
    Bc7Quality TextureQuality = Bc7Quality.Balanced, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WebSettings? Web = null);
internal sealed record ProjectSettings(string Name, string StartupScene, int Version = 1,
    ProjectWindow? Window = null, BuildSettings? Build = null, ProjectLayers? Layers = null,
    string? ProjectVersion = null, Dictionary<string, Key>? Input = null, string? ScriptNamespace = null)
{
    /// <summary>The input actions asset the game starts with, relative to Assets/.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InputMap { get; init; }
    /// <summary>The buses and snapshots of the audio mixer. Null uses the default ones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AudioMixerSettings? Audio { get; init; }
    /// <summary>The options of a player who has not chosen any. Null uses the neutral ones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlayerOptionSettings? Options { get; init; }

    /// <summary>The quality tiers and each platform's own. Null has the standard ones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectQuality? Quality { get; init; }
    /// <summary>Whether the editor's scene view starts in its 2D mode. Null is no, as in projects from before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SceneView2D { get; init; }
    /// <summary>The string tables, the languages and the fonts of the game. Null takes every table and the first one's first language.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalizationSettings? Localization { get; init; }
    /// <summary>The options a new player starts with, on the quality tier of the platform. The tiers themselves are in <see cref="Quality"/>.</summary>
    internal PlayerOptionSettings? StartOptions(bool web = false) => Quality?.Over(Options ?? new(), web) ?? Options;
    [JsonIgnore]
    public string ReleaseVersion => ProjectVersion ?? Build?.Version ?? "1.0.0";
}
internal sealed record SceneFile(string Name, Scene Scene, string Revision);

internal sealed partial class Workspace(string path)
{
    public const string ProjectExtension = ".vulturedproj";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        IncludeFields = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string PathOnDisk { get; } = Path.GetFullPath(path);
    public string Assets => Path.Combine(PathOnDisk, "Assets");
    public PrefabAssets Prefabs => new(new ProjectAssets(Assets));
    private string Scenes => Path.Combine(PathOnDisk, "Scenes");
    public string ProjectFile => FindProjectFile()
        ?? throw new FileNotFoundException($"No {ProjectExtension} file in '{PathOnDisk}'.");

    public ProjectSettings Settings => ParseSettings(Read(ProjectFile));
    /// <summary>When the settings were last written, by this process or another.</summary>
    internal DateTime SettingsStamp => File.GetLastWriteTimeUtc(ProjectFile);

    private string? FindProjectFile()
    {
        if (!Directory.Exists(PathOnDisk)) return null;
        var files = Directory.GetFiles(PathOnDisk, "*" + ProjectExtension);
        if (files.Length > 1) throw new InvalidDataException($"This folder contains multiple {ProjectExtension} files.");
        return files.SingleOrDefault();
    }

    private static ProjectSettings ParseSettings(string json)
    {
        var settings = JsonSerializer.Deserialize<ProjectSettings>(json, Json);
        if (settings is null || settings.Version != 1 || string.IsNullOrWhiteSpace(settings.Name))
            throw new InvalidDataException("Invalid or unsupported project manifest.");
        CheckName(settings.StartupScene);
        if (settings.ProjectVersion is { } version) CheckVersion(version);
        if (settings.Window is { } window) CheckWindow(window);
        settings.Layers?.Validate();
        settings.Audio?.Validate();
        settings.Options?.Validate();
        settings.Quality?.Validate();
        settings.Localization?.Validate();
        ValidateInput(settings.Input);
        if (settings.ScriptNamespace is { } name && !Regex.IsMatch(name, @"\A[\p{L}_][\p{L}\p{Nd}_]*(?:\.[\p{L}_][\p{L}\p{Nd}_]*)*\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException($"'{name}' is not a C# namespace.");
        return settings;
    }

    internal static string ProjectStem(string name)
    {
        var stem = Regex.Replace(name.Trim(), @"[^\p{L}\p{Nd}_-]+", "-").Trim('-');
        if (stem.Length > 64) stem = stem[..64].TrimEnd('-');
        return stem.Length == 0 ? "App" : ReservedName().IsMatch(stem) ? "App-" + stem : stem;
    }

    public ProjectSettings Initialize(string name, bool demo = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Directory.CreateDirectory(PathOnDisk);
        using var locked = Lock();
        if (FindProjectFile() is not null || File.Exists(ScenePath("Main")))
            throw new IOException("This project already exists.");
        Directory.CreateDirectory(Scenes);
        Directory.CreateDirectory(Path.Combine(Assets, "Scripts"));
        var settings = new ProjectSettings(name, "Main", ProjectVersion: "1.0.0");
        var scene = SceneEditing.NewScene(demo);
        ProjectGitTemplates.Write(PathOnDisk);
        Write(ScenePath(settings.StartupScene), SceneSerializer.Save(scene), overwrite: false);
        Write(Path.Combine(PathOnDisk, ProjectStem(name) + ProjectExtension), JsonSerializer.Serialize(settings, Json), overwrite: false);
        return settings;
    }

    public string[] ListScenes() => Directory.EnumerateFiles(Scenes, "*.scene.json")
        .Select(file => Path.GetFileName(file)[..^".scene.json".Length]).Order(StringComparer.Ordinal).ToArray();

    /// <param name="name">A scene, or the Assets path of a prefab to open as a <see cref="PrefabDocument"/>.</param>
    public SceneFile Load(string name)
    {
        var path = ScenePath(name);
        if (!File.Exists(path)) throw Missing(name);
        var source = Read(path);
        return new(name, ReadScene(name, source), Revision(source));
    }

    /// <summary>Refuses a name that the player cannot load, before the work or the process that needs it starts.</summary>
    /// <param name="orPrefab">Whether the Assets path of a prefab will do.</param>
    /// <exception cref="FileNotFoundException">There is no such scene.</exception>
    internal void CheckScene(string name, bool orPrefab = false)
    {
        if (!(orPrefab && ProjectAssets.IsPrefab(name) ? File.Exists(ScenePath(name)) : ListScenes().Contains(name, StringComparer.Ordinal))) throw Missing(name);
    }

    private FileNotFoundException Missing(string name) =>
        new(ProjectAssets.IsPrefab(name) ? $"There is no prefab '{name}'." : $"There is no scene '{name}'. Scenes: {string.Join(", ", ListScenes())}.");

    /// <summary>The scene in <paramref name="source"/>, written as a scene file or by <see cref="SceneSerializer.Save"/>.</summary>
    internal Scene ReadScene(string name, string source)
    {
        var json = new ProjectAssets(Assets).ResolveReferences(source);
        using var document = JsonDocument.Parse(json);
        if (ProjectAssets.IsPrefab(name) && !document.RootElement.TryGetProperty("root", out _)) return Prefabs.Resolve(PrefabDocument.Read(json));
        // Until first save, derive legacy IDs from the scene name and hierarchy position.
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("root", out var root) && Legacy(root))
        {
            var data = JsonNode.Parse(json)!;
            FillIds(data["root"]!.AsObject(), name.ToUpperInvariant());
            return Loaded(Decode(data.ToJsonString()));
        }
        return Loaded(Decode(json));

        Scene Loaded(Scene scene)
        {
            Prefabs.Resolve(scene);
            LoadBakes(scene);
            return scene;
        }
    }

    public SceneFile CreateScene(string name, bool demo)
    {
        CheckName(name);
        using var locked = Lock();
        var scene = SceneEditing.NewScene(demo);
        var json = SceneSerializer.Save(scene);
        Write(ScenePath(name), json, overwrite: false);
        return new(name, scene, Revision(json));
    }

    public SceneFile ImportScene(string source, string name)
    {
        CheckName(name);
        using var locked = Lock();
        var scene = Decode(new ProjectAssets(Assets).ResolveReferences(File.ReadAllText(source)));
        var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(source))!;
        foreach (var key in BakeAssets.References(scene.Baking))
        {
            var destination = BakePath(key);
            if (!File.Exists(destination))
                WriteBakeFile(destination, File.ReadAllBytes(Path.Combine(sourceDirectory, key)));
        }
        LoadBakes(scene);
        var json = new ProjectAssets(Assets).SaveReferences(SceneSerializer.Save(scene));
        Write(ScenePath(name), json, overwrite: false);
        return new(name, scene, Revision(json));
    }

    public ProjectSettings SetStartup(string name)
    {
        CheckName(name);
        using var locked = Lock();
        Load(name);
        var settings = Settings with { StartupScene = name };
        SaveSettings(settings);
        return settings;
    }

    public SceneFile Load(string name, IEnumerable<string> additive)
    {
        var primary = Load(name);
        var layers = additive.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(item => !item.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(Load).ToArray();
        return layers.Length == 0 ? primary : primary with { Scene = Compose(primary.Scene, layers) };
    }

    public static Scene Compose(Scene primary, IEnumerable<SceneFile> additive)
    {
        var scene = Decode(SceneSerializer.Save(primary));
        foreach (var file in additive)
        {
            var group = CopyLayer(file);
            scene.Root.Add(group);
        }
        return scene;
    }

    internal static Node CopyLayer(SceneFile file)
    {
        var source = SceneSerializer.SaveSubtree(file.Scene.Root);
        var ids = SceneEditing.Traverse(file.Scene.Root).Select(node => node.Id).ToHashSet();
        var scope = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(file.Name.ToUpperInvariant())).AsSpan(0, 16));
        var group = SceneSerializer.LoadSubtree(PrefabAssets.RenameIds(source,
            id => ids.Contains(id) ? PrefabAssets.DerivedId(scope, id) : id));
        group.Name = file.Name;
        return group;
    }

    public ProjectSettings UpdateWindow(Func<ProjectWindow, ProjectWindow> change)
    {
        using var locked = Lock();
        var current = Settings;
        var window = change(current.Window ?? new());
        CheckWindow(window);
        var settings = current with { Window = window };
        SaveSettings(settings);
        return settings;
    }

    /// <summary>Saves whether the editor's scene view starts in its 2D mode.</summary>
    public ProjectSettings UpdateSceneView2D(bool on)
    {
        using var locked = Lock();
        var settings = Settings with { SceneView2D = on ? true : null };
        SaveSettings(settings);
        return settings;
    }

    /// <summary>Saves how exports for the browser behave; null goes back to the defaults.</summary>
    public WebSettings UpdateWeb(Func<WebSettings, WebSettings?> change)
    {
        using var locked = Lock();
        var current = Settings;
        var build = current.Build ?? new(Version: current.ReleaseVersion);
        var web = change(build.Web ?? new());
        web?.Validate();
        SaveSettings(current with { Build = build with { Web = web == new WebSettings() ? null : web } });
        return web ?? new();
    }

    public void SaveBuildSettings(BuildSettings build)
    {
        using var locked = Lock();
        SaveSettings(Settings with { Build = build });
    }

    public ProjectSettings UpdateProject(string name, string version, string startup, ProjectWindow window, Dictionary<string, Key>? input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        CheckVersion(version);
        CheckWindow(window);
        ValidateInput(input);
        using var locked = Lock();
        Load(startup);
        var settings = Settings with { Name = name, ProjectVersion = version, StartupScene = startup, Window = window, Input = input };
        SaveSettings(settings);
        return settings;
    }

    private void SaveSettings(ProjectSettings settings) => Write(ProjectFile, JsonSerializer.Serialize(settings, Json));

    private static void ValidateInput(Dictionary<string, Key>? input)
    {
        if (input is null) return;
        foreach (var (name, key) in input) InputBindings.Validate(name, key);
    }

    private static void CheckVersion(string version)
    {
        if (!Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Use a version such as 1.0.0 or 1.0.0-beta.1.");
    }

    private static void CheckWindow(ProjectWindow window)
    {
        if (window.Width is < 480 or > 7680 || window.Height is < 320 or > 4320)
            throw new ArgumentException("Window size must be from 480×320 to 7680×4320.");
        if (window.Samples is not (1 or 2 or 4 or 8))
            throw new ArgumentException("MSAA samples must be 1, 2, 4 or 8.");
        if (!Enum.IsDefined(window.Mode)) throw new ArgumentException("Window mode must be Windowed, Borderless or Exclusive.");
        if (window.FrameRateCap is < 0 or > 1000)
            throw new ArgumentException("The frame-rate cap must be from 1 to 1000, or 0 for no limit.");
        if (window.MinimumWidth < 0 || window.MinimumWidth > window.Width || window.MinimumHeight < 0 || window.MinimumHeight > window.Height)
            throw new ArgumentException("The minimum window size must be from 0 to the window size.");
    }

    public string GetRevision(string name) => Revision(Read(ScenePath(name)));

    /// <summary>Writes a scene. One whose file is gone is written again.</summary>
    /// <param name="expectedRevision">The revision being replaced, or null for a scene that has no file.</param>
    public string Save(string name, Scene scene, string? expectedRevision)
    {
        using var locked = Lock();
        var path = ScenePath(name);
        // A file that is gone holds nothing to lose. Git also removes a folder it leaves empty.
        if (!File.Exists(path)) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        else if (GetRevision(name) != expectedRevision) Conflict(name);
        return SaveCore(name, scene);
    }

    public object Edit(string name, string? expectedRevision, Func<Scene, object> edit)
    {
        using var locked = Lock();
        var file = Load(name);
        if (expectedRevision is not null && expectedRevision != file.Revision) Conflict(name);
        var settings = ProjectAssets.IsPrefab(name) ? SceneSerializer.SaveSettings(file.Scene).GetRawText() : null;
        var changed = edit(file.Scene);
        if (settings is not null && SceneSerializer.SaveSettings(file.Scene).GetRawText() != settings)
            throw new InvalidOperationException("Light, sky, post-processing and the other settings belong to a scene. A prefab has none.");
        return new { scene = name, revision = SaveCore(name, file.Scene), changed };
    }

    public FileStream Lock()
    {
        var lockPath = Path.Combine(PathOnDisk, ".editor.lock");
        var deadline = Environment.TickCount64 + 3000;
        while (true)
        {
            try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (Environment.TickCount64 < deadline) { Thread.Sleep(35); }
        }
    }

    public static Scene Decode(string json) => SceneDocument.Decode(json);

    public static bool IsValidName(string name) =>
        name is not null && ValidName().IsMatch(name) && !ReservedName().IsMatch(name);

    public static void CheckName(string name)
    {
        if (!IsValidName(name))
            throw new ArgumentException("Use 1–64 letters, digits, underscores or hyphens, beginning with a letter or digit.");
    }

    /// <param name="durable">
    /// Wait until the contents are on the disk, so a power cut after the rename cannot leave an empty file. It takes
    /// milliseconds per file, so it is for the user's work and not for files the editor can write again.
    /// </param>
    public static void Write(string path, string contents, bool overwrite = true, bool durable = false)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Encoding.UTF8.GetBytes(contents));
                if (durable) stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
    }

    public static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public string BakePath(string key)
    {
        if (!ValidBakeName().IsMatch(key)) throw new ArgumentException("Invalid bake filename.", nameof(key));
        return Path.Combine(Scenes, key);
    }

    public void LoadBakes(Scene scene) => BakeAssets.Load(scene, key => File.OpenRead(BakePath(key)));

    public string SaveBake(string scene, string suffix, ReadOnlySpan<byte> content)
    {
        CheckName(scene);
        var key = $"{scene}.{Convert.ToHexString(SHA256.HashData(content))[..24]}.{suffix}";
        var path = BakePath(key);
        using var locked = Lock();
        if (!File.Exists(path)) WriteBakeFile(path, content);
        return key;
    }

    private static void WriteBakeFile(string path, ReadOnlySpan<byte> content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\.[0-9A-F]{24}\.(navmesh|pvs|lightmap|probes)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ValidBakeName();

    internal string ScenePath(string name)
    {
        if (ProjectAssets.IsPrefab(name)) return new ProjectAssets(Assets).TextureFile(name);
        CheckName(name);
        return Path.Combine(Scenes, name + ".scene.json");
    }

    private string SaveCore(string name, Scene scene)
    {
        if (ProjectAssets.IsPrefab(name)) return Revision(Prefabs.Save(name, scene));
        var json = new ProjectAssets(Assets).SaveReferences(SceneSerializer.Save(scene));
        Write(ScenePath(name), json, durable: true);
        return Revision(json);
    }

    private static void Conflict(string name) =>
        throw new InvalidOperationException($"{(ProjectAssets.IsPrefab(name) ? "Prefab" : "Scene")} '{name}' changed on disk. Reload it before applying this edit.");

    public static string Revision(string contents) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents)));

    private static bool Legacy(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object
        && (!node.TryGetProperty("id", out var id) || id.ValueKind == JsonValueKind.Null
            || (id.TryGetGuid(out var guid) && guid == Guid.Empty)
            || (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array
                && children.EnumerateArray().Any(Legacy)));

    private static void FillIds(JsonObject node, string key)
    {
        if (node["id"] is null || node["id"]!.ToString() == Guid.Empty.ToString())
            node["id"] = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString();
        if (node["children"] is not JsonArray children) return;
        for (var index = 0; index < children.Count; index++)
            FillIds(children[index]!.AsObject(), $"{key}/{index}");
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z")]
    private static partial Regex ValidName();

    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();
}
