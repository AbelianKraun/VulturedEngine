using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Logic;

namespace Vultured.Editor;

/// <summary>
/// Checks the saved files of a project without a GPU: references to missing assets and scripts, scenes that do not load or
/// hold invalid components, shaders and surface graphs that do not compile, and texts without a translation.
/// </summary>
internal static class ProjectScan
{
    private const string SceneExtension = ".scene.json";

    /// <summary>
    /// The assets that do not import. It cooks the ones that changed, like the editor when it opens, and reads the tilesets
    /// and compressed sounds, which ship as they are.
    /// </summary>
    public static Problem[] Import(ProjectAssets assets, CancellationToken cancel = default) =>
        [.. assets.WarmImportedAssets(cancel).Concat(assets.UnreadableAssets()).Select(failure => new Problem(ProblemOrigin.Import, ProblemSource.Assets, LogLevel.Error, $"Cannot import: {failure.Message}") { Asset = failure.Asset }),
            .. ModelWarnings(assets),
            .. assets.UnstreamableTextures().Select(texture => new Problem(ProblemOrigin.Import, ProblemSource.Assets, LogLevel.Warning,
                $"It is set to stream and stays whole: {texture.Reason}") { Asset = texture.Asset })];

    /// <summary>The names, sizes and times of the files under <paramref name="folder"/>, without the scripts, which compile and do not import.</summary>
    public static string State(string folder) => string.Join('\n', new DirectoryInfo(folder).EnumerateFiles("*", ProjectAssets.Recursive)
        .Where(file => file.Extension.ToLowerInvariant() is not (".cs" or ".tmp"))
        .Select(file => $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}").Order(StringComparer.Ordinal));

    private static IEnumerable<Problem> ModelWarnings(ProjectAssets assets)
    {
        foreach (var key in assets.ListModels())
        {
            IReadOnlyList<string> warnings;
            // One that does not import is listed above.
            try { warnings = assets.ModelWarnings(key); }
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            foreach (var warning in warnings) yield return new(ProblemOrigin.Import, ProblemSource.Assets, LogLevel.Warning, warning) { Asset = key };
        }
    }

    /// <param name="scriptTypes">The compiled behaviours, or null when the scripts do not compile and nothing can tell which are missing.</param>
    /// <param name="logicTypes">The tasks and conditions for graphs, those of the engine included, or null when nothing can tell which are missing.</param>
    public static Problem[] Run(Workspace project, IReadOnlyCollection<string>? scriptTypes, IReadOnlyList<LogicType>? logicTypes = null)
    {
        var problems = new List<Problem>();
        var assets = new ProjectAssets(project.Assets);
        Shaders(assets, problems);
        var broken = Materials(assets, problems);
        var strings = new StringProblems(project, assets, problems);
        strings.CheckScripts(project, problems);
        problems.AddRange(AnimatorControllerProblems.Assets(assets));
        problems.AddRange(LogicProblems.Assets(assets, logicTypes));
        problems.AddRange(AvatarEditing.Problems(assets));
        problems.AddRange(RigEditing.Problems(assets));
        var prefabs = Prefabs(project, assets, scriptTypes, problems);
        var dialogues = StoryScan.Dialogues(assets, problems);
        var missing = MissingAssets(assets, problems);

        foreach (var (document, references) in missing)
            if (!document.StartsWith("Scenes/", StringComparison.Ordinal))
            {
                var asset = document.StartsWith("Assets/", StringComparison.Ordinal) ? document["Assets/".Length..] : null;
                foreach (var reference in references)
                    if (asset is not null && prefabs.TryGetValue(asset, out var prefab) && Users(prefab, reference) is { Length: > 0 } nodes)
                        problems.AddRange(nodes.Select(node => Missing(reference) with { Asset = asset, NodeId = (Guid?)node["id"], Node = (string?)node["name"] }));
                    else problems.Add(Missing(reference) with { Asset = asset, File = asset is null ? document : null });
            }
        foreach (var key in prefabs.Keys) CheckPrefab(project, assets, key, missing.GetValueOrDefault("Assets/" + key) ?? [], strings, problems);
        foreach (var name in project.ListScenes())
            CheckScene(project, assets, name, missing.GetValueOrDefault($"Scenes/{name}{SceneExtension}") ?? [], broken, scriptTypes, strings, dialogues, problems);
        return [.. problems];
    }

    private static Problem Missing(string reference) => new(ProblemOrigin.Scan, ProblemSource.References, LogLevel.Error,
        reference.StartsWith("guid:", StringComparison.Ordinal)
            ? $"The asset {reference} is missing. Restore the file and its .meta file."
            : $"The asset '{reference}' is missing.");

    private static Dictionary<string, string[]> MissingAssets(ProjectAssets assets, List<Problem> problems)
    {
        try
        {
            return assets.MissingReferences().GroupBy(item => item.Document, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(item => item.Reference).ToArray(), StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException or UnauthorizedAccessException)
        {
            // A duplicate GUID or a damaged document. The document has its own entry when it is a scene, prefab or material.
            problems.Add(new(ProblemOrigin.Scan, ProblemSource.References, LogLevel.Error, $"Missing references are not listed until this is fixed: {error.Message}"));
            return [];
        }
    }

    /// <summary>Compiles the shader assets. An object whose shader is wrong still draws, as an error pattern.</summary>
    private static void Shaders(ProjectAssets assets, List<Problem> problems)
    {
        foreach (var key in assets.ListShaders())
            try
            {
                foreach (var (file, errors) in ShaderCook.Check(key, assets))
                    problems.AddRange(PlayProblems.ShaderErrors(errors, LogLevel.Error, file).Select(problem => problem with { Origin = ProblemOrigin.Scan }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Error, $"Cannot read the shader: {error.Message}") { Asset = key });
            }
    }

    /// <summary>Checks the shared materials and returns the ones that cannot be drawn, with the reason.</summary>
    private static Dictionary<string, string> Materials(ProjectAssets assets, List<Problem> problems)
    {
        var broken = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in assets.ListMaterials())
            try { _ = assets.ReadMaterial(key).Graph?.Compile(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                broken[key] = error.Message;
                problems.Add(new(ProblemOrigin.Scan, error is ArgumentException ? ProblemSource.Shaders : ProblemSource.Assets, LogLevel.Error,
                    error is ArgumentException ? $"Surface graph: {error.Message}" : $"Cannot read the material: {error.Message}") { Asset = key });
            }
        return broken;
    }

    private static Dictionary<string, JsonObject> Prefabs(Workspace project, ProjectAssets assets, IReadOnlyCollection<string>? scriptTypes, List<Problem> problems)
    {
        var prefabs = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var key in assets.ListPrefabs())
            try
            {
                var root = JsonNode.Parse(Workspace.Read(Path.Combine(project.Assets, key)))!.AsObject();
                prefabs.Add(key, root);
                if (scriptTypes is null) continue;
                foreach (var node in Nodes(root))
                    foreach (var type in (node["behaviours"] as JsonArray ?? []).Select(type => (string)type!).Where(type => !scriptTypes.Contains(type)))
                        problems.Add(MissingScript(type) with { Asset = key, NodeId = (Guid?)node["id"], Node = (string?)node["name"] });
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or NullReferenceException)
            {
                problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Error, $"Cannot read the prefab: {error.Message}") { Asset = key });
            }
        return prefabs;
    }

    /// <summary>Checks what a prefab sets itself. What it takes from a nested or base prefab is listed with that one.</summary>
    private static void CheckPrefab(Workspace project, ProjectAssets assets, string key, string[] missing, StringProblems strings, List<Problem> problems)
    {
        Scene scene;
        try { scene = project.Load(key).Scene; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Error, $"The prefab does not load: {error.GetBaseException().Message}") { Asset = key });
            return;
        }
        var root = scene.Root.Children[0];
        var overrides = SceneEditing.Traverse(root).Where(node => PrefabAssets.InstanceOf(node) == node).SelectMany(PrefabAssets.Overrides).ToArray();
        foreach (var node in SceneEditing.Traverse(root))
        {
            if (MissingPart(node, assets) is { } part) problems.Add(part with { Asset = key, NodeId = node.Id, Node = node.Name });
            var linked = PrefabAssets.InstanceOf(node)?.Prefab!.Ids.ContainsValue(node.Id) == true;
            if (!linked) problems.AddRange(strings.Check(node).Select(problem => problem with { Asset = key }));
            if (!linked && node.Components?.Animator is { } animator)
                problems.AddRange(AnimatorControllerProblems.Object(animator, assets).Select(problem => problem with { Asset = key, NodeId = node.Id, Node = node.Name }));
            if (!linked)
                problems.AddRange(LogicProblems.Values(node, assets).Select(message => new Problem(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Warning, message) { Asset = key, NodeId = node.Id, Node = node.Name }));
            foreach (var type in ComponentEditing.Types)
            {
                if (linked && !overrides.Any(item => item.Node == node.Id && item.At($"components/{type.Section}"))) continue;
                try { type.Validate(node, assets); }
                // The reference it lacks has its own entry.
                catch (Exception error) when (error is not OutOfMemoryException && missing.Any(error.Message.Contains)) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Error, $"{type.Label}: {error.Message}") { Asset = key, NodeId = node.Id, Node = node.Name });
                }
            }
        }
    }

    /// <summary>A part of a model its import settings or a new file took away. The node draws nothing until it gets another mesh.</summary>
    private static Problem? MissingPart(Node node, ProjectAssets assets)
    {
        if (node.Components?.MeshRenderer is not { } renderer) return null;
        foreach (var key in (string?[])[renderer.Mesh, renderer.Material])
            if (ModelPartKey.TryParse(key, out var part))
                try
                {
                    if (!assets.HasModelPart(part))
                        return new(ProblemOrigin.Scan, ProblemSource.References, LogLevel.Error, $"The model {part.Asset} no longer has the part {part.Path}. Add the model again or choose another mesh.");
                }
                // The model has its own entry when it is missing or does not import.
                catch (Exception error) when (error is not OutOfMemoryException) { }
        return null;
    }

    private static Problem MissingScript(string type) =>
        new(ProblemOrigin.Scan, ProblemSource.References, LogLevel.Error, $"No C# file under Assets defines the behaviour {type}.");

    private static void CheckScene(Workspace project, ProjectAssets assets, string name, string[] missing, Dictionary<string, string> brokenMaterials,
        IReadOnlyCollection<string>? scriptTypes, StringProblems strings, Dictionary<string, DialogueAsset> dialogues, List<Problem> problems)
    {
        Scene? scene = null;
        Exception? failure = null;
        JsonObject? root = null;
        try
        {
            if (missing.Length > 0) root = JsonNode.Parse(Workspace.Read(project.ScenePath(name)))?["root"] as JsonObject;
            scene = project.Load(name).Scene;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failure = error; }

        // The components that refuse their settings, by node.
        var invalid = new Dictionary<Guid, Problem>();
        // The game runs without its colour table, so this does not stop Play.
        if (scene?.Rendering.PostProcessing.Lut is { Length: > 0 } table && !missing.Contains(table))
            try { assets.ValidateColorTable(table); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                problems.Add(new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Error, $"Color grading: {error.Message}") { Scene = name });
            }
        if (scene is not null) problems.AddRange(StoryScan.Links(scene, dialogues).Select(problem => problem with { Scene = name }));
        foreach (var node in scene is null ? [] : SceneEditing.Traverse(scene.Root))
        {
            foreach (var type in ComponentEditing.Types)
                try { type.Validate(node, assets); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    invalid.TryAdd(node.Id, InScene(new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Error, $"{type.Label}: {error.Message}"), node));
                }
            if (node.Components?.Animator is { } animator)
                problems.AddRange(AnimatorControllerProblems.Object(animator, assets).Select(problem => InScene(problem, node) with { BlocksPlay = false }));
            problems.AddRange(LogicProblems.Values(node, assets).Select(message => InScene(new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Warning, message), node) with { BlocksPlay = false }));
            foreach (var type in node.Behaviours)
                if (scriptTypes?.Contains(type) == false) problems.Add(InScene(MissingScript(type), node));
            if (MissingPart(node, assets) is { } part) problems.Add(InScene(part, node) with { BlocksPlay = false });
            problems.AddRange(strings.Check(node).Select(problem => problem with { Scene = name }));
            if (GraphError(node) is { } graph)
                problems.Add(InScene(new(ProblemOrigin.Scan, ProblemSource.Shaders, LogLevel.Error, graph), node));
        }

        foreach (var reference in missing)
        {
            // An asset lost with its .meta file has no path left, and the scene does not load without it.
            var blocks = failure is not null && reference.StartsWith("guid:", StringComparison.Ordinal);
            var users = root is null ? [] : Users(root, reference);
            foreach (var user in users)
            {
                var id = (Guid?)user["id"];
                problems.Add(Missing(reference) with
                {
                    Scene = name, NodeId = id, Node = (string?)user["name"], BlocksPlay = blocks || id is { } known && invalid.Remove(known),
                });
            }
            if (users.Length == 0) problems.Add(Missing(reference) with { Scene = name, BlocksPlay = blocks });
        }
        problems.AddRange(invalid.Values);
        if (failure is not null && !missing.Any(reference => reference.StartsWith("guid:", StringComparison.Ordinal)))
            problems.Add(new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Error, $"The scene does not load: {failure.GetBaseException().Message}") { Scene = name, BlocksPlay = true });

        Problem InScene(Problem problem, Node node) => problem with { Scene = name, NodeId = node.Id, Node = node.Name, BlocksPlay = true };

        string? GraphError(Node node)
        {
            if (node.Components is not { } components) return null;
            if (components.Surface is { } surface)
            {
                try { _ = surface.Graph?.Compile(); }
                catch (ArgumentException error) { return $"Surface graph: {error.Message}"; }
                return null;
            }
            return components.MeshRenderer?.Material is { } key && key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)
                && brokenMaterials.TryGetValue(key[MaterialAssets.Prefix.Length..], out var reason)
                ? $"The material {key[MaterialAssets.Prefix.Length..]} cannot be drawn: {reason}" : null;
        }
    }

    /// <summary>A node document and those below it. The copy of the prefab that an instance keeps is not part of the scene.</summary>
    private static IEnumerable<JsonObject> Nodes(JsonObject node) =>
        [node, .. (node["children"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(Nodes)];

    /// <summary>The nodes under <paramref name="root"/> whose own settings name <paramref name="reference"/>.</summary>
    private static JsonObject[] Users(JsonObject root, string reference) =>
        [.. Nodes(root).Where(node => node.Any(entry => entry.Key is not ("children" or "name" or "tag") && Mentions(entry.Value, reference, entry.Key)))];

    /// <summary>Whether a setting holds the asset key itself, a mesh or material inside it, a shared material, or a list with it.</summary>
    private static bool Names(string setting, string reference) => setting == reference
        || setting.StartsWith("glb:", StringComparison.Ordinal) && setting.IndexOf('#') is var end and > 4 && setting[4..end] == reference
        || setting.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal) && setting[MaterialAssets.Prefix.Length..] == reference
        || setting.Split(';').Contains(reference, StringComparer.Ordinal);

    private static bool Mentions(JsonNode? value, string reference, string field) => value switch
    {
        JsonObject nested => nested.Any(entry => !(field == "prefab" && entry.Key == "baseline") && Mentions(entry.Value, reference, entry.Key)),
        JsonArray list => list.Any(item => Mentions(item, reference, field)),
        JsonValue text => text.TryGetValue<string>(out var content) && Names(content, reference),
        _ => false,
    };
}
