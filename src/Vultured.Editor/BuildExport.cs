using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StbImageSharp;
using Vultured.Physics;

namespace Vultured.Editor;

internal static partial class BuildExport
{
    public static async Task<object> Build(Workspace project, string output, string? sceneName, CancellationToken token,
        BuildSettings? options = null)
    {
        options ??= project.Settings.Build ?? new();
        if (!Enum.IsDefined(options.TextureQuality)) throw new ArgumentOutOfRangeException(nameof(options.TextureQuality));
        var webSettings = options.Web ?? new();
        webSettings.Validate();
        var rid = options.Runtime ?? PlayerPublish.DefaultRid;
        var web = rid == PlayerPublish.WebRid;
        if (!PlayerPublish.Rids.Contains(rid, StringComparer.Ordinal))
            throw new ArgumentException($"Unsupported runtime '{rid}'.");
        if (options.Configuration is not ("Debug" or "Release"))
            throw new ArgumentException("Configuration must be Debug or Release.");

        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(output, project.PathOnDisk));
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("Build output already exists. Choose a new directory.");
        var relative = Path.GetRelativePath(project.PathOnDisk, target).Split(Path.DirectorySeparatorChar)[0];
        if (new[] { "Assets", "Scenes", "Library", ".build-cache" }.Contains(relative, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Build output must be outside Assets, Scenes and the import cache.");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var staged = target + "." + Guid.NewGuid().ToString("N") + ".staging";
        Directory.CreateDirectory(staged);
        try
        {
            var snapshot = new Workspace(Path.Combine(staged, ".source"));
            ProjectSettings settings;
            SceneFile[] scenes, prefabs, content;
            BuildAsset[] dependencies;
            string startup;
            string[] additive;
            BuildBranding branding;
            ImageResult? webIcon = null;
            InputActionMap? inputActions;
            LocalizationSettings? localization;
            var icon = web ? null : AssetKey(options.Icon);
            var splash = web ? null : AssetKey(options.Splash);
            using (project.Lock())
            {
                settings = project.Settings;
                inputActions = project.ReadInputMap(settings);
                localization = project.ReadLocalization(settings);
                branding = new BuildBranding(options.Name ?? settings.Name, options);
                startup = sceneName ?? options.Scenes?.FirstOrDefault() ?? settings.StartupScene;
                var extraScenes = (options.Additive ?? []).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(name => !name.Equals(startup, StringComparison.OrdinalIgnoreCase)).ToArray();
                additive = extraScenes;
                var names = options.Scenes ?? [startup, .. extraScenes];
                if (extraScenes.Any(name => !names.Contains(name, StringComparer.Ordinal)))
                    throw new ArgumentException("Startup additive scenes must be included in the build.");
                if (!names.Contains(startup, StringComparer.Ordinal) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                    throw new ArgumentException("Build scenes must be unique and include the startup scene.");
                scenes = names.Select(project.Load).ToArray();
                var source = new ProjectAssets(project.Assets);
                if (web && webSettings.Installable && AssetKey(options.Icon) is { } webIconKey)
                {
                    source.ValidateImage(webIconKey);
                    using var file = source.Open(webIconKey);
                    webIcon = ImageResult.FromStream(file, ColorComponents.RedGreenBlueAlpha);
                }
                prefabs = SpawnablePrefabs(project, source, scenes, options.ExtraAssets ?? []);
                content = [.. scenes, .. prefabs];
                var requested = Requested(project, source, content, options.ExtraAssets ?? [], new[] { icon, splash }.OfType<string>())
                    // A spawnable prefab ships cooked, below, not as the JSON its name points at.
                    .Where(asset => !prefabs.Any(prefab => prefab.Name == asset.Key))
                    .Where(asset => web || !asset.Key.EndsWith(ShaderAsset.WebExtension, StringComparison.OrdinalIgnoreCase)).ToArray();
                var native = requested.Select(asset => asset.Key).Where(ProjectAssets.HasNativeAsset);
                dependencies = requested.Concat(native.Select(key => new BuildAsset(key, BuildAssetKind.Native))).Distinct().ToArray();
                var captured = new ProjectAssets(snapshot.Assets);
                var keys = dependencies.Select(asset => asset.Key).Distinct(StringComparer.Ordinal).ToArray();
                foreach (var key in keys.Concat(keys.SelectMany(source.CookDependencies)).Distinct(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    Copy(source.TextureFile(key), captured.TextureFile(key));
                    if (!ProjectAssets.HasNativeAsset(key)) continue;
                    _ = source.Metadata(key);
                    Copy(source.TextureFile(key + ProjectAssets.MetaExtension), captured.TextureFile(key + ProjectAssets.MetaExtension));
                }
                foreach (var key in scenes.SelectMany(entry => BakeAssets.References(entry.Scene.Baking)).Distinct(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    Copy(project.BakePath(key), snapshot.BakePath(key));
                }
                CopyScripts(project, snapshot);
            }

            var assets = new ProjectAssets(snapshot.Assets);
            var usesPhysX = false;
            var usesVideo = dependencies.Any(asset => ProjectAssets.IsCompressedAudio(asset.Key));
            foreach (var scene in content)
            {
                ValidateReferences(scene.Scene, assets);
                ComponentEditing.ValidateScene(scene.Scene, assets);
                if (scene.Scene.Landscape is { } landscape) new LandscapeEditing(assets).Validate(landscape);
                usesPhysX |= scene.Scene.Landscape?.Collision == true ||
                    SceneEditing.Traverse(scene.Scene.Root).Any(node => BuildReport.UsesPhysX(node.Components));
                usesVideo |= SceneEditing.Traverse(scene.Scene.Root).Any(node => node.Components?.Video?.File is { Length: > 0 });
            }
            if (splash is not null) assets.ValidateImage(splash);
            var buildFiles = Path.Combine(staged, ".compile");
            Directory.CreateDirectory(buildFiles);
            BuildIcons? icons = null;
            string? executableIcon = null;
            if (icon is not null)
            {
                using var source = assets.Open(icon);
                icons = new BuildIcons(ImageResult.FromStream(source, ColorComponents.RedGreenBlueAlpha));
                if (rid.StartsWith("win-", StringComparison.Ordinal))
                {
                    executableIcon = Path.Combine(buildFiles, "app.ico");
                    using var outputIcon = File.Create(executableIcon);
                    icons.WriteIco(outputIcon);
                }
            }
            var publishProperties = Path.Combine(buildFiles, "player.props");
            branding.WritePublishProperties(publishProperties, executableIcon);
            var scripts = await new ScriptSources(snapshot).Compile(token, options.Configuration, project.PathOnDisk);
            var assembly = new ScriptAssembly(scripts.Assembly);
            string? webRegistry = null;
            try
            {
                // Fails for a node that names a missing behaviour.
                _ = content.SelectMany(scene => assembly.Components(Scene.AuthoredNodes(scene.Scene.Root))).Count();
                if (web)
                {
                    webRegistry = Path.Combine(snapshot.PathOnDisk, "WebBehaviourRegistry.g.cs");
                    // All of them: a node that a script builds names its behaviours only at runtime.
                    WriteWebBehaviourRegistry(webRegistry, assembly.Types, assembly.LogicNames);
                }
            }
            finally { assembly.Unload(); }

            // The browser uploads the desktop's block-compressed textures as they are, without their largest mip levels.
            var cache = new CookCache(ProjectAssets.CacheDirectory(project.PathOnDisk), options.TextureQuality);
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            BuildShaders? shaders = null;
            var warnings = new List<BuildWarning>();
            if (web) warnings.AddRange(ShaderCook.Web(dependencies, content, assets));
            else
            {
                shaders = ShaderCook.Desktop(dependencies, content, assets, scripts.Assembly, cache, entries, token);
                if (shaders.Compiler)
                    warnings.Add(new(startup, "Shader compiler", "Scripts create shaders or surface graphs while the game runs, so the game carries the GLSL compiler and compiles those when it needs them."));
            }
            var reducedAssets = Path.Combine(buildFiles, "web-assets");
            foreach (var asset in dependencies)
            {
                token.ThrowIfCancellationRequested();
                var cooked = cache.Asset(asset, assets);
                if (web && asset.Kind != BuildAssetKind.Raw)
                    cooked = WebAssetSize.Reduce(cooked, Path.Combine(reducedAssets, $"{entries.Count}.easset"),
                        assets.ImportSettings(asset.Key).WebMaxSize);
                entries.Add(asset.Entry, cooked);
            }
            CookHulls(content.Select(scene => scene.Scene), assets, cache, entries, token);
            var assetIndex = Path.Combine(snapshot.PathOnDisk, ProjectAssets.NativeIndexEntry);
            File.WriteAllText(assetIndex, System.Text.Json.JsonSerializer.Serialize(assets.AssetIndex(
                dependencies.Where(asset => asset.Kind == BuildAssetKind.Native).Select(asset => asset.Key))));
            entries.Add(ProjectAssets.NativeIndexEntry, assetIndex);
            foreach (var scene in content)
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(SceneSerializer.Save(scene.Scene)));
                entries.Add(prefabs.Contains(scene) ? PlayerPackage.PrefabEntry(scene.Name) : PlayerPackage.SceneEntry(scene.Name),
                    cache.Get("Scene", input, (_, result) => CookedDocument.WriteScene(result, scene.Scene)));
            }
            foreach (var key in scenes.SelectMany(entry => BakeAssets.References(entry.Scene.Baking)).Distinct(StringComparer.Ordinal))
                entries.Add(PlayerPackage.BakeEntry(key), snapshot.BakePath(key));
            if (!web && scripts.Assembly is { } bytes)
            {
                var compiled = Path.Combine(snapshot.PathOnDisk, PlayerPackage.Scripts);
                File.WriteAllBytes(compiled, bytes);
                entries.Add(PlayerPackage.Scripts, compiled);
            }
            var payload = rid.StartsWith("osx-", StringComparison.Ordinal)
                ? Path.Combine(staged, branding.FileName + ".app", "Contents", "MacOS") : staged;
            Directory.CreateDirectory(payload);
            var pack = Path.Combine(payload, PlayerPackage.Pack);
            AssetPack.Write(pack, entries, token);
            var report = new BuildReport(rid, [.. web ? content.SelectMany(file => BuildReport.WebWarnings(file)) : [], .. warnings],
                BuildReport.Measure(dependencies, entries), new FileInfo(pack).Length, shaders);
            File.WriteAllText(Path.Combine(staged, BuildReport.FileName), JsonSerializer.Serialize(report, Workspace.Json));
            if (web)
            {
                WebPack.Split(pack, token);
                WriteManifest();
                if (webSettings.Installable) WebInstall.Write(payload, branding.Name, options.Description, webSettings.Orientation, webIcon);
            }
            else Directory.Delete(snapshot.PathOnDisk, recursive: true);
            await PlayerPublish.Run(payload, buildFiles, rid, options.Configuration, publishProperties, token,
                web ? ScriptProject.Includes(ScriptProject.Escape(snapshot.PathOnDisk) + "/") : null, webRegistry, shaderCompiler: shaders is not { Compiler: false });
            if (web) Directory.Delete(snapshot.PathOnDisk, recursive: true);
            Directory.Delete(buildFiles, recursive: true);
            if (!web && usesPhysX && !File.Exists(Path.Combine(payload, "runtimes", rid, "native", PhysXLibrary(rid))))
                throw new InvalidOperationException($"A build scene uses PhysX. Build the native library for {rid} before exporting.");
            if (!web && usesVideo && !Directory.Exists(Path.Combine(payload, "ffmpeg")))
                throw new InvalidOperationException($"A build scene uses video or compressed audio. Stage FFmpeg for {rid} before exporting.");

            if (!web) WriteManifest();
            var player = web ? "index.html" : branding.Package(rid, staged, target, payload, icons);
            token.ThrowIfCancellationRequested();
            Directory.Move(staged, target);
            return new
            {
                output = target, scene = startup, scenes = scenes.Select(scene => new { scene.Name, scene.Revision }),
                revision = scenes.Single(scene => scene.Name == startup).Revision, platform = rid, options.Configuration,
                player = Path.Combine(target, player), pack = web ? WebPack.Manifest : Path.GetRelativePath(staged, pack),
                entries = entries.Count, cacheHits = cache.Hits, cacheMisses = cache.Misses,
                cache.CookMilliseconds,
                scriptDiagnostics = scripts.Diagnostics,
                report = Path.Combine(target, BuildReport.FileName), report.PackBytes, report.AssetBytes,
                report.Warnings, report.Assets, report.Shaders,
            };

            void WriteManifest() => File.WriteAllText(Path.Combine(payload, PlayerPackage.Manifest),
                JsonSerializer.Serialize(new PlayerSettings(branding.Name, startup, scenes.Select(scene => scene.Name).ToArray(),
                    options.Version, settings.Window, icon, options.Configuration, settings.Layers, additive, splash, settings.Input, options.Company, inputActions, settings.Audio,
                    settings.StartOptions(web), settings.Quality?.Tiers, web ? webSettings : null, localization), Workspace.Json));
        }
        finally { WorkFolder.Delete(staged); }
    }

    /// <summary>Refuses the names, version and images that an export would refuse, before its work starts.</summary>
    /// <exception cref="ArgumentException">The version or the bundle identifier is wrong.</exception>
    internal static void CheckOptions(Workspace project, BuildSettings options)
    {
        _ = new BuildBranding(options.Name ?? project.Settings.Name, options);
        var assets = new ProjectAssets(project.Assets);
        string?[] images = options.Runtime != PlayerPublish.WebRid ? [options.Icon, options.Splash] : options.Web?.Installable == true ? [options.Icon] : [];
        foreach (var key in images.Select(AssetKey).OfType<string>()) assets.ValidateImage(key);
    }

    internal static void WriteWebBehaviourRegistry(string file, IReadOnlyCollection<string> types, IReadOnlyCollection<string> logic)
    {
        using var writer = File.CreateText(file);
        writer.WriteLine("""
            #nullable enable
            namespace Vultured.Web;

            internal static partial class BehaviourRegistry
            {
            """);
        Write("CreatePublished", "Vultured.Behaviour", types);
        Write("CreatePublishedLogic", "Vultured.Logic.LogicPart", logic);
        writer.WriteLine("}");

        void Write(string method, string result, IReadOnlyCollection<string> names)
        {
            // A switch without cases is a warning, which stops a build for the web. The player goes without the method.
            if (names.Count == 0) return;
            writer.WriteLine($$"""
                    static partial void {{method}}(string name, ref {{result}}? made)
                    {
                        switch (name)
                        {
                """);
            foreach (var type in names)
            {
                // The linker recognizes constant assembly-qualified names, including private nested types.
                var name = JsonSerializer.Serialize(type);
                var qualified = JsonSerializer.Serialize(type + ", Vultured.Web");
                writer.WriteLine($"            case {name}:");
                writer.WriteLine($"                made = ({result})System.Activator.CreateInstance(System.Type.GetType({qualified}, throwOnError: true)!)!;");
                writer.WriteLine("                break;");
            }
            writer.WriteLine("""
                        }
                    }
                """);
        }
    }

    private static string? AssetKey(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace('\\', '/');

    /// <summary>Adds the hulls of every mesh that a collider of the scenes splits, so that no player has to.</summary>
    internal static void CookHulls(IEnumerable<Scene> scenes, ProjectAssets assets, CookCache cache, IDictionary<string, string> entries, CancellationToken token)
    {
        var meshes = new SceneRays(assets);
        foreach (var node in scenes.SelectMany(scene => SceneEditing.Traverse(scene.Root)))
            foreach (var settings in CompoundShapes.Decompositions(node))
            {
                token.ThrowIfCancellationRequested();
                if (meshes.MeshFor(node) is not { } mesh) continue;
                var key = ConvexDecomposition.Key(mesh, settings);
                entries.TryAdd(PackageEntries.HullsEntry(key), assets.CookHulls(mesh, settings, key, cache));
            }
    }

    private static string PhysXLibrary(string rid) => rid.Split('-')[0] switch
    {
        "win" => "libmagicphysx.dll",
        "osx" => "libmagicphysx.dylib",
        _ => "libmagicphysx.so",
    };

    /// <summary>What a build carries: the assets its scenes, scripts, materials and options name, with the files those need.</summary>
    internal static IEnumerable<BuildAsset> Requested(Workspace project, ProjectAssets source, IEnumerable<SceneFile> content, IEnumerable<string> extraAssets, IEnumerable<string> branding)
    {
        var graph = content.SelectMany(entry => BuildDependencies.ForScene(entry.Scene, source));
        var named = extraAssets.Select(path => path.Replace((char)92, '/')).Concat(ScriptAssetKeys(project, source)).ToArray();
        // A heightmap can also be loaded as a file or an image.
        var extra = named.Select(key => new BuildAsset(key, ProjectAssets.HasNativeAsset(key) ? BuildAssetKind.Native : BuildAssetKind.Raw))
            .Concat(named.Where(source.IsHeightmap).Select(key => new BuildAsset(key, BuildAssetKind.Heightmap)));
        var materials = source.ListMaterials().SelectMany(key => BuildDependencies.ForMaterial(key, source));
        // A script can put any of them on a collider, as it can any material on a node.
        var surfaces = source.ListSurfaceTypes().SelectMany(key => BuildDependencies.ForSurfaceType(key, source));
        // A script can blend to any of them.
        var weathers = source.ListWeatherProfiles().SelectMany(key => BuildDependencies.ForWeatherProfile(key, source));
        // A script can give any of them to an Animator.
        var controllers = source.ListAnimatorControllers().SelectMany(key => BuildDependencies.ForAnimatorController(key, source));
        // A script can give any of them to a node.
        var graphs = source.ListGraphs().SelectMany(key => BuildDependencies.ForGraph(key, source));
        // The player can choose any language of the game.
        var localization = project.ReadLocalization(project.Settings);
        var languages = (localization?.Tables ?? []).SelectMany(key => BuildDependencies.ForStringTable(key, source))
            .Concat((localization?.Fonts ?? []).Select(key => new BuildAsset(key, BuildAssetKind.Raw)));
        return graph.Concat(extra).Concat(materials).Concat(surfaces).Concat(weathers).Concat(languages).Concat(controllers).Concat(graphs).Concat(branding.Select(key => new BuildAsset(key, BuildAssetKind.Pixels)))
            .SelectMany(asset => ProjectAssets.IsTileset(asset.Key) ? BuildDependencies.ForTileset(asset.Key, source)
                : ProjectAssets.IsSpriteRig(asset.Key) ? BuildDependencies.ForSpriteRig(asset.Key, source)
                : ProjectAssets.IsShaderAsset(asset.Key) ? BuildDependencies.ForShader(asset.Key, source)
                : ProjectAssets.IsDialogue(asset.Key) ? BuildDependencies.ForDialogue(asset.Key, source)
                : ProjectAssets.IsGraph(asset.Key) ? [asset with { Kind = BuildAssetKind.Raw }] : [asset])
            .SelectMany(asset => ProjectAssets.IsAudio(asset.Key) ? BuildDependencies.ForSound(asset, source) : [asset]).Distinct();
    }

    /// <summary>Copies every script under Assets/ to the same project-relative path in <paramref name="snapshot"/>.</summary>
    /// <summary>
    /// The assets the project's scripts name in a string literal, such as <c>App.LoadTexture("spark.png")</c>: every
    /// quoted text that is the key of a file under Assets/, other than a script. They ship as <c>build.extraAssets</c> do,
    /// so a texture or sound a script loads by a literal key needs no list. Keys built at runtime still need the list. A clip
    /// of another model, such as <c>"Walks.glb#Walk"</c>, names that model.
    /// </summary>
    internal static IEnumerable<string> ScriptAssetKeys(Workspace project, ProjectAssets assets) => ScriptLiterals(project)
        .Select(static text => AnimationLibrary.Split(text) is var (model, _) && ProjectAssets.IsModel(model) ? model : text).Distinct(StringComparer.Ordinal)
        .Where(key => key.Contains('.') && !key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && IsAssetFile(assets, key));

    private static IEnumerable<string> ScriptLiterals(Workspace project) => new ScriptSources(project).List()
        .SelectMany(file => StringLiteral().Matches(File.ReadAllText(Path.Combine(project.PathOnDisk, file))))
        .Select(match => match.Groups[1].Value)
        .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The prefabs a script can spawn: those a string literal names, with or without <c>.prefab.json</c>, those in
    /// <c>build.extraAssets</c>, those a script field holds on a node of a scene or of another spawnable prefab, and those
    /// surface types and the surface responses of a scene play. Each is resolved and stands in a scene of its own, so the build checks, cooks and reports it like the scenes.
    /// </summary>
    internal static SceneFile[] SpawnablePrefabs(Workspace project, ProjectAssets assets, IEnumerable<SceneFile> scenes, IEnumerable<string> extraAssets)
    {
        var found = new Dictionary<string, SceneFile>(StringComparer.Ordinal);
        var pending = new Queue<string>(ScriptLiterals(project).Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => PrefabService.Key(text.Replace(@"\\", "/")))
            .Concat(extraAssets.Where(ProjectAssets.IsPrefab).Select(PrefabService.Key))
            .Concat(assets.ListSurfaceTypes().Select(assets.ReadSurfaceType).SelectMany(type => new[] { type.ImpactPrefab, type.BreakPrefab, type.FootstepPrefab })
                .Concat(scenes.SelectMany(file => file.Scene.SurfaceEffects.Responses).Select(response => response.Prefab))
                .Where(key => !string.IsNullOrEmpty(key)).Select(key => PrefabService.Key(key!)))
            .Concat(assets.ListGraphs().SelectMany(key => BuildDependencies.AssetsOf(assets.ReadGraph(key))).Where(ProjectAssets.IsPrefab).Select(PrefabService.Key))
            .Concat(scenes.SelectMany(file => PrefabFields(file.Scene))));
        while (pending.TryDequeue(out var key))
        {
            if (found.ContainsKey(key) || !IsAssetFile(assets, key)) continue;
            var scene = new Scene();
            scene.Root.Add(assets.ReadPrefab(key));
            found.Add(key, new(key, scene, ""));
            foreach (var nested in PrefabFields(scene)) pending.Enqueue(nested);
        }
        return [.. found.Values];
    }

    private static IEnumerable<string> PrefabFields(Scene scene) => SceneEditing.Traverse(scene.Root)
        .SelectMany(node => node.BehaviourFields?.Values.SelectMany(fields => fields.Select(entry => entry.Value)) ?? [])
        .OfType<JsonObject>().Where(value => value.ContainsKey(ScriptValue.AssetKey))
        .Select(value => (string)ScriptValue.Read(ScriptFieldKind.Asset, value))
        .Where(ProjectAssets.IsPrefab).Select(PrefabService.Key);

    private static bool IsAssetFile(ProjectAssets assets, string key)
    {
        try { return assets.ContainsRaw(key); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>A one-line C# string literal, escapes included; group 1 is its text.</summary>
    [GeneratedRegex(@"""((?:[^""\\\r\n]|\\.)*)""")]
    private static partial Regex StringLiteral();

    internal static void CopyScripts(Workspace project, Workspace snapshot)
    {
        foreach (var file in new ScriptSources(project).List())
            Copy(Path.Combine(project.PathOnDisk, file), Path.Combine(snapshot.PathOnDisk, file));
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private static void ValidateReferences(Scene scene, ProjectAssets assets)
    {
        var modelKeys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var node in SceneEditing.Traverse(scene.Root))
        {
            if (node.Components?.MeshRenderer is not { } renderer) continue;
            foreach (var key in new[] { renderer.Mesh, renderer.Material }.OfType<string>())
            {
                if (key == renderer.Material && key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal))
                {
                    assets.ReadMaterial(key[MaterialAssets.Prefix.Length..]);
                    continue;
                }
                if (key.StartsWith("builtin:", StringComparison.Ordinal))
                {
                    if ((key == renderer.Mesh && !SceneEditing.Primitives.Skip(1).Contains(key[8..], StringComparer.Ordinal))
                        || (key == renderer.Material && key is not ("builtin:Ground" or "builtin:Default")))
                        throw new InvalidDataException($"Node '{node.Name}' uses unknown built-in asset '{key}'.");
                    continue;
                }
                if (!ModelPartKey.TryParse(key, out var part))
                    throw new InvalidDataException($"Node '{node.Name}' uses unsupported asset key '{key}'.");
                var asset = part.Asset;
                if (!modelKeys.TryGetValue(asset, out var keys))
                {
                    var root = ModelHierarchy.CreateHierarchy(assets.Read(asset), asset);
                    modelKeys[asset] = keys = SceneEditing.Traverse(root).Select(part => part.Components?.MeshRenderer?.Mesh)
                        .OfType<string>().ToHashSet(StringComparer.Ordinal);
                }
                if (!keys.Contains(key == renderer.Material ? (part with { Variant = null }).ToString() : key)) throw new InvalidDataException($"Node '{node.Name}' uses missing GLB part '{key}'.");
            }
        }
        var components = SceneEditing.Traverse(scene.Root).Select(node => node.Components).OfType<NodeComponents>().ToList();
        foreach (var key in components.SelectMany(c => new[] { c.SpotLight?.Cookie, c.AreaLight?.Image }).Where(key => !string.IsNullOrEmpty(key)).OfType<string>())
            assets.ValidateImage(key);
        foreach (var key in components.Select(c => c.PostVolume?.Lut).Append(scene.Rendering.PostProcessing.Lut).Where(key => !string.IsNullOrEmpty(key)).OfType<string>().Distinct())
            assets.ValidateColorTable(key);
        foreach (var key in components.Select(c => c.PointLight?.Cookie).OfType<string>().Distinct())
            assets.LoadCube(key);
        foreach (var key in components.SelectMany(c => new[] { c.PointLight?.Profile, c.SpotLight?.Profile }).Distinct())
            LightProfileEditing.Check(key, assets);
        if (scene.Rendering.SkyboxKey is { } skybox) assets.ValidateSkybox(skybox);
    }
}
