using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal static class BuildDependencies
{
    public static IEnumerable<BuildAsset> ForScene(Scene scene, ProjectAssets? source = null)
    {
        var assets = new HashSet<BuildAsset>();
        var prefabs = new List<string>();
        foreach (var node in SceneEditing.Traverse(scene.Root))
        {
            foreach (var key in new[] { node.Components?.MeshRenderer?.Mesh, node.Components?.MeshRenderer?.Material, node.Components?.Breakable?.InteriorMaterial })
                if (key is not null && key.StartsWith("glb:", StringComparison.Ordinal) && key.IndexOf('#') is var end && end > 4)
                    Add(key[4..end], BuildAssetKind.Native);

            foreach (var fields in node.BehaviourFields?.Values.OfType<JsonObject>() ?? [])
                foreach (var reference in fields.Select(entry => entry.Value).OfType<JsonObject>())
                    if (reference.ContainsKey(ScriptValue.AssetKey))
                    {
                        var named = (string)ScriptValue.Read(ScriptFieldKind.Asset, reference);
                        if (ProjectAssets.IsGraph(named)) assets.UnionWith(ForGraph(named, source));
                        else if (ProjectAssets.IsDialogue(named)) assets.UnionWith(ForDialogue(named, source));
                        else Add(named);
                    }

            if (node.Prefab is { } link) prefabs.Add(link.Asset);
            var c = node.Components;
            if (c?.MeshRenderer?.Overrides is { } overrides) assets.UnionWith(SurfaceTextures(overrides.Over(new SurfaceSettings()), source));
            Add(c?.Water?.FlowMap, BuildAssetKind.Linear);
            Add(c?.Water?.NormalMap, BuildAssetKind.Linear);
            Add(c?.Animator?.Asset, BuildAssetKind.Native);
            if (c?.Animator is { } animator)
            {
                if (animator.Controller is { Length: > 0 } controller) assets.UnionWith(ForAnimatorController(controller, source));
                foreach (var clip in (animator.BlendSpaces ?? []).SelectMany(static space => space.Points).Select(static point => point.Clip)
                    .Concat((animator.Layers ?? []).Select(static layer => layer.Motion)).Append(animator.Clip)) assets.UnionWith(ForClip(clip));
            }
            if (c?.CharacterRagdoll is { } falls) assets.UnionWith([.. ForClip(falls.FaceUpClip), .. ForClip(falls.FaceDownClip)]);
            // A name that a script registers is no file.
            foreach (var graph in new[] { c?.StateMachine?.Graph, c?.BehaviourTree?.Graph })
                if (graph is not null && ProjectAssets.IsGraph(graph)) assets.UnionWith(ForGraph(graph, source));
            Add(c?.Path?.Module, BuildAssetKind.Native);
            Add(c?.Audio?.Clip);
            Add(c?.Video?.File);
            if (c?.Dialogue?.Asset is { Length: > 0 } dialogue) assets.UnionWith(ForDialogue(dialogue, source));
            Add(c?.Subtitles?.Track, BuildAssetKind.Raw);
            foreach (var step in c?.Cutscene?.Steps ?? [])
            {
                if (step.Dialogue is { Length: > 0 } talk) assets.UnionWith(ForDialogue(talk, source));
                Add(step.Voice);
                assets.UnionWith(ForClip(step.Clip));
            }
            Add(c?.Particles?.Texture, BuildAssetKind.Color);
            Add(c?.Trail?.Texture, BuildAssetKind.Color);
            Add(c?.Sprite?.Texture, BuildAssetKind.Color);
            Add(c?.Sprite?.NormalMap, BuildAssetKind.Normal);
            Add(c?.Sprite?.EmissionMap, BuildAssetKind.Color);
            if (c?.SpriteRig?.Rig is { Length: > 0 } rig) assets.UnionWith(ForSpriteRig(rig, source));
            Add(c?.SpriteRig?.Texture, BuildAssetKind.Color);
            Add(c?.Light2D?.Cookie, BuildAssetKind.Color);
            if (c?.Tilemap?.Tileset is { Length: > 0 } tileset) assets.UnionWith(ForTileset(tileset, source));
            Add(c?.Decal?.AlbedoTexture, BuildAssetKind.Color);
            Add(c?.Decal?.NormalTexture, BuildAssetKind.Normal);
            Add(c?.Projector?.Image, BuildAssetKind.Color);
            Add(c?.Widget?.Image, BuildAssetKind.Color);
            Add(c?.Widget?.Skin, BuildAssetKind.Color);
            Add(c?.SpotLight?.Cookie, BuildAssetKind.Color);
            Add(c?.AreaLight?.Image, BuildAssetKind.Color);
            foreach (var profile in new[] { c?.PointLight?.Profile, c?.SpotLight?.Profile })
                if (profile is not null && !LightProfile.IsBuiltIn(profile)) Add(profile, BuildAssetKind.Raw);
            if (c?.Breakable?.Fracture is { } fracture && ProjectAssets.IsFracture(fracture)) Add(fracture, BuildAssetKind.Raw);
            if (c?.CharacterRagdoll?.Profile is { } ragdoll && ProjectAssets.IsRagdoll(ragdoll)) Add(ragdoll, BuildAssetKind.Raw);
            Add(c?.PostVolume?.Lut, BuildAssetKind.Color);
            Add(c?.PhotoMode?.Logo, BuildAssetKind.Color);
            foreach (var layer in c?.DynamicLayers?.Layers ?? []) Add(layer.Texture, BuildAssetKind.Color);
            foreach (var face in c?.PointLight?.Cookie?.Split(';') ?? []) Add(face, BuildAssetKind.Pixels);
            if (c?.Surface is { } surface) assets.UnionWith(SurfaceTextures(surface, source));
            if (c?.Paint is { } paint)
            {
                var albedo = c.Surface?.Albedo;
                if (c.Surface is null && c.MeshRenderer?.Material is { } shared && shared.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal))
                    albedo = source?.ReadMaterial(shared[MaterialAssets.Prefix.Length..]).Albedo;
                Add(paint.Source ?? albedo, BuildAssetKind.Pixels);
            }
        }
        Add(scene.Rendering.SkyboxKey);
        Add(scene.Rendering.PostProcessing.Lut, BuildAssetKind.Color);
        Add(scene.Landscape?.Heightmap, BuildAssetKind.Heightmap);
        foreach (var layer in scene.Landscape?.EditLayers ?? []) Add(layer.Stamp?.Image, BuildAssetKind.Heightmap);
        foreach (var response in scene.SurfaceEffects.Responses) assets.UnionWith(SurfaceEffectAssets(response.Decal, source, response.Sounds));
        foreach (var layer in scene.Landscape?.Layers ?? [])
            foreach (var image in new[] { layer.Texture, layer.NormalMap, layer.RoughnessMap, layer.OcclusionMap, layer.HeightMap })
                Add(image, BuildAssetKind.Pixels);
        if (source is not null)
            foreach (var key in new PrefabAssets(source).Dependencies(prefabs)) Add(key, BuildAssetKind.Raw);
        return assets;

        void Add(string? key, BuildAssetKind kind = BuildAssetKind.Native)
        {
            if (!string.IsNullOrWhiteSpace(key)) assets.Add(Reference(key, kind, source));
        }
    }

    /// <summary>A material, its textures and those of its parents, which an instance shows again when a script reverts it.</summary>
    public static IEnumerable<BuildAsset> ForMaterial(string key, ProjectAssets source)
    {
        foreach (var material in (IEnumerable<string>)[key, .. source.MaterialParents(key)])
        {
            yield return Reference(material, BuildAssetKind.Native, source);
            foreach (var asset in SurfaceTextures(source.ReadMaterial(material), source)) yield return asset;
        }
    }

    /// <summary>A tileset and the images its tiles show, however the game names it.</summary>
    public static IEnumerable<BuildAsset> ForTileset(string key, ProjectAssets? source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        if (source?.ReadTileset(key) is not { } tiles) yield break;
        if (tiles.Texture is { Length: > 0 } texture) yield return Reference(texture, BuildAssetKind.Color, source);
        if (tiles.NormalMap is { Length: > 0 } normal) yield return Reference(normal, BuildAssetKind.Normal, source);
    }

    /// <summary>A sprite rig and the images of its parts.</summary>
    public static IEnumerable<BuildAsset> ForSpriteRig(string key, ProjectAssets? source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        if (source?.ReadSpriteRig(key) is not { } rig) yield break;
        if (rig.Texture is { Length: > 0 } texture) yield return Reference(texture, BuildAssetKind.Color, source);
        if (rig.NormalMap is { Length: > 0 } normal) yield return Reference(normal, BuildAssetKind.Normal, source);
        if (rig.EmissionMap is { Length: > 0 } emission) yield return Reference(emission, BuildAssetKind.Color, source);
    }

    /// <summary>A surface type, its sounds and its decal. The build finds its prefabs with the ones scripts spawn.</summary>
    public static IEnumerable<BuildAsset> ForSurfaceType(string key, ProjectAssets source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        var type = source.ReadSurfaceType(key);
        foreach (var asset in SurfaceEffectAssets(type.ImpactDecal, source, type.Footsteps, type.Impacts, type.Slides, type.Breaks)) yield return asset;
    }

    /// <summary>A weather profile and its sounds.</summary>
    public static IEnumerable<BuildAsset> ForWeatherProfile(string key, ProjectAssets source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        foreach (var sound in source.ReadWeatherProfile(key).Sounds) yield return Reference(sound.Clip, BuildAssetKind.Native, source);
    }

    /// <summary>A string table and the textures, sounds and other files its languages use.</summary>
    public static IEnumerable<BuildAsset> ForStringTable(string key, ProjectAssets source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        var table = source.ReadStringTable(key);
        foreach (var asset in table.Rows.Where(row => row.IsAsset).SelectMany(row => table.Languages.Select(language => row[language])).OfType<string>().Distinct())
        {
            yield return Reference(asset, BuildAssetKind.Native, source);
            if (ProjectAssets.IsImage(asset)) yield return Reference(asset, BuildAssetKind.Color, source);
        }
    }

    /// <summary>The model a clip of another character comes from. A clip of the model itself needs nothing.</summary>
    public static IEnumerable<BuildAsset> ForClip(string? clip) =>
        AnimationLibrary.Split(clip) is var (model, _) && ProjectAssets.IsModel(model) ? [new(model, BuildAssetKind.Native)] : [];

    /// <summary>An animator controller and the models whose clips it takes.</summary>
    public static IEnumerable<BuildAsset> ForAnimatorController(string key, ProjectAssets? source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        // A file that is gone is named by the build when it cooks it.
        if (source?.Has(key) != true) yield break;
        foreach (var asset in source.ReadAnimatorController(key).Clips.SelectMany(ForClip)) yield return asset;
    }

    /// <summary>A dialogue and the voices of its lines.</summary>
    public static IEnumerable<BuildAsset> ForDialogue(string key, ProjectAssets? source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        // A file that is gone is named by the build when it cooks it.
        if (source?.Has(key) != true) yield break;
        foreach (var voice in source.ReadDialogue(key, out _).Voices) yield return Reference(voice, BuildAssetKind.Native, source);
    }

    /// <summary>A state machine or a behaviour tree with the assets that the fields of its tasks and conditions name, the graphs it runs among them.</summary>
    public static IEnumerable<BuildAsset> ForGraph(string key, ProjectAssets? source)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>([key]);
        while (pending.TryDequeue(out var graph))
        {
            if (!found.Add(graph)) continue;
            yield return Reference(graph, BuildAssetKind.Raw, source);
            if (source?.Has(graph) != true) continue;
            var read = source.ReadGraph(graph);
            // Play animation takes a clip of another character by its name.
            foreach (var text in read.Parts.SelectMany(static part => part.Fields?.Select(static entry => entry.Value) ?? []).OfType<JsonValue>())
                if (text.TryGetValue<string>(out var name))
                    foreach (var clip in ForClip(name).Where(clip => source.Has(clip.Key))) yield return clip;
            foreach (var asset in AssetsOf(read))
                if (ProjectAssets.IsGraph(asset)) pending.Enqueue(asset);
                else if (ProjectAssets.IsDialogue(asset))
                {
                    foreach (var part in ForDialogue(asset, source)) yield return part;
                }
                // The build finds prefabs with those of the scripts, and cooks them like scenes.
                else if (!ProjectAssets.IsPrefab(asset)) yield return Reference(asset, BuildAssetKind.Native, source);
        }
    }

    /// <summary>The assets that the fields of a graph's parts name.</summary>
    public static IEnumerable<string> AssetsOf(Logic.LogicGraph graph) => graph.Parts
        .SelectMany(part => part.Fields?.Select(entry => entry.Value) ?? []).OfType<JsonObject>().Where(value => value.ContainsKey(ScriptValue.AssetKey))
        .Select(value => (string)ScriptValue.Read(ScriptFieldKind.Asset, value)).Where(asset => asset.Length > 0);

    /// <summary>A sound and the track of subtitles beside it, which <see cref="Subtitles.PlayClip"/> looks for.</summary>
    public static IEnumerable<BuildAsset> ForSound(BuildAsset sound, ProjectAssets source)
    {
        yield return sound;
        if (source.TrackBeside(sound.Key) is { } track) yield return Reference(track, BuildAssetKind.Raw, source);
    }

    private static IEnumerable<BuildAsset> SurfaceEffectAssets(SurfaceDecal? decal, ProjectAssets? source, params SurfaceSoundSet?[] sets)
    {
        foreach (var clip in sets.SelectMany(set => set?.Clips ?? [])) yield return Reference(clip, BuildAssetKind.Native, source);
        if (decal?.AlbedoTexture is { Length: > 0 } albedo) yield return Reference(albedo, BuildAssetKind.Color, source);
        if (decal?.NormalTexture is { Length: > 0 } normal) yield return Reference(normal, BuildAssetKind.Normal, source);
    }

    /// <summary>A custom shader and the WGSL twin the browser draws it with.</summary>
    public static IEnumerable<BuildAsset> ForShader(string key, ProjectAssets? source)
    {
        yield return Reference(key, BuildAssetKind.Raw, source);
        if (source?.Has(ShaderAsset.WebTwin(key)) == true) yield return Reference(ShaderAsset.WebTwin(key), BuildAssetKind.Raw, source);
    }

    private static IEnumerable<BuildAsset> SurfaceTextures(SurfaceSettings surface, ProjectAssets? source)
    {
        foreach (var (key, kind) in new (string?, BuildAssetKind)[]
        {
            (surface.Albedo, BuildAssetKind.Color),
            (surface.EmissiveMap, BuildAssetKind.Color),
            (surface.NormalMap, BuildAssetKind.Normal),
            (surface.ClearCoatNormalMap, BuildAssetKind.Normal),
            (surface.MetallicRoughnessMap, BuildAssetKind.Linear),
            (surface.OcclusionMap, BuildAssetKind.Linear),
            (surface.HeightMap, BuildAssetKind.Linear),
            (surface.ToonRamp, BuildAssetKind.Linear),
        })
            if (!string.IsNullOrWhiteSpace(key)) yield return Reference(key, kind, source);
        if (surface.Shader is { Length: > 0 } shader)
            foreach (var asset in ForShader(shader, source)) yield return asset;
        foreach (var value in surface.AllShaderParameters?.Values ?? [])
            if (value.Image is { Length: > 0 } image) yield return Reference(image, BuildAssetKind.Color, source);
    }

    private static BuildAsset Reference(string key, BuildAssetKind kind, ProjectAssets? source) =>
        new(key.Replace((char)92, (char)47), kind switch
        {
            BuildAssetKind.Color when source?.PreferredSrgb(key) == false => BuildAssetKind.Linear,
            BuildAssetKind.Native when !ProjectAssets.HasNativeAsset(key) => BuildAssetKind.Raw,
            _ => kind,
        });
}
