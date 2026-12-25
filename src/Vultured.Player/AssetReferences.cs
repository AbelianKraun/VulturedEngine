using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Player;

/// <summary>Project documents store identity independently of the runtime's path and subresource keys.</summary>
internal sealed partial class ProjectAssets
{
    private const string GuidPrefix = "guid:";
    private static readonly JsonSerializerOptions Formatted = new() { WriteIndented = true };

    internal string SaveReferences(string json)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        return VisitReferences(json, key =>
        {
            if (ids.TryGetValue(key, out var id)) return id;
            if (!IsProjectAsset(key) || !File.Exists(CheckedPath(key))) return key;
            return ids[key] = GuidPrefix + Metadata(key).Guid.ToString("D");
        });
    }

    private Dictionary<Guid, string> ReferenceIndex()
    {
        var index = new Dictionary<Guid, string>();
        foreach (var key in ListFiles())
        {
            var path = CheckedPath(key + MetaExtension);
            if (!File.Exists(path)) continue;
            var id = ReadMeta(path).Guid;
            if (!index.TryAdd(id, key))
                throw new InvalidDataException($"Duplicate asset GUID '{id}' for '{key}' and '{index[id]}'.");
        }
        return index;
    }

    internal string ResolveReferences(string json)
    {
        if (!json.Contains(GuidPrefix, StringComparison.Ordinal)) return json;
        Dictionary<Guid, string>? index = null;
        return VisitReferences(json, key =>
        {
            if (!key.StartsWith(GuidPrefix, StringComparison.Ordinal)) return key;
            if (!Guid.TryParse(key.AsSpan(GuidPrefix.Length), out var id))
                throw new InvalidDataException($"Invalid asset reference '{key}'.");
            return (index ??= ReferenceIndex()).TryGetValue(id, out var path) ? path
                : throw new FileNotFoundException($"Asset GUID '{id}' is missing. Restore the asset and its .meta file.");
        });
    }

    private IEnumerable<string> ReferenceDocuments()
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(directory))!;
        var scenes = Path.Combine(root, "Scenes");
        if (Directory.Exists(scenes))
            foreach (var file in Directory.EnumerateFiles(scenes, "*.scene.json")) yield return file;
        foreach (var file in Directory.EnumerateFiles(root, "*" + Workspace.ProjectExtension)) yield return file;
        foreach (var key in ListFiles().Where(key => IsMaterial(key) || IsPrefab(key) || IsPreset(key) || IsTileset(key) || IsSurfaceType(key) || IsWeatherProfile(key) || IsDialogue(key) || IsAnimatorController(key) || IsSpriteRig(key) || IsAvatar(key) || IsGraph(key))) yield return CheckedPath(key);
        // A model names the project materials that replace its own, and its avatar, in its import settings.
        foreach (var key in ListModels())
            if (File.Exists(CheckedPath(key + MetaExtension)) && Workspace.Read(CheckedPath(key + MetaExtension)) is var meta
                && (meta.Contains(MaterialRemapField, StringComparison.Ordinal) || meta.Contains("\"avatar\"", StringComparison.Ordinal)))
                yield return CheckedPath(key + MetaExtension);
    }

    private const string MaterialRemapField = "materialRemap";

    /// <summary>A document's path from the project's folder. Import settings go by the asset they belong to.</summary>
    private static string DocumentName(string root, string file)
    {
        var name = Path.GetRelativePath(root, file).Replace('\\', '/');
        return name.EndsWith(MetaExtension, StringComparison.Ordinal) ? name[..^MetaExtension.Length] : name;
    }

    internal string[] ReferencesTo(string key)
    {
        var path = CheckedPath(key);
        var id = File.Exists(path + MetaExtension) ? GuidPrefix + ReadMeta(path + MetaExtension).Guid.ToString("D") : null;
        var root = Path.GetDirectoryName(Path.GetFullPath(directory))!;
        var result = new List<string>();
        foreach (var file in ReferenceDocuments())
        {
            var found = false;
            VisitDocument(file, Workspace.Read(file), value =>
            {
                found |= value == key || value == id;
                return value;
            });
            if (found) result.Add(DocumentName(root, file));
        }
        result.AddRange(ModelUsers(key).Concat(AtlasUsers(key)).Concat(TablesNaming(key).Select(use => use.Table)).Select(user => "Assets/" + user));
        return result.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>The models that name the file <paramref name="key"/>. One that cannot be read names nothing.</summary>
    private string[] ModelUsers(string key, string? except = null) => [.. ListModels().Where(model =>
    {
        if (model == key || model == except) return false;
        try { return ImportDependencies(model).Contains(key, StringComparer.Ordinal); }
        catch (Exception error) when (error is not OutOfMemoryException) { return false; }
    })];

    /// <summary>The atlases that pack the image <paramref name="key"/>. One whose folder is gone packs nothing.</summary>
    private IEnumerable<string> AtlasUsers(string key)
    {
        if (!IsRasterImage(key)) return [];
        var path = CheckedPath(key);
        return ListFiles().Where(IsAtlas).Where(atlas =>
        {
            try { return ReadAtlas(atlas).Packs(CheckedPath(atlas), path); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException) { return false; }
        }).ToArray();
    }

    internal sealed record MissingAsset(string Document, string Reference);

    internal MissingAsset[] MissingReferences()
    {
        var index = ReferenceIndex();
        var root = Path.GetDirectoryName(Path.GetFullPath(directory))!;
        var missing = new HashSet<MissingAsset>();
        foreach (var file in ReferenceDocuments())
        {
            var document = DocumentName(root, file);
            VisitDocument(file, Workspace.Read(file), key =>
            {
                var absent = key.StartsWith(GuidPrefix, StringComparison.Ordinal)
                    ? !Guid.TryParse(key.AsSpan(GuidPrefix.Length), out var id) || !index.ContainsKey(id)
                    : key.Length != 0 && !key.StartsWith("builtin:", StringComparison.Ordinal) && !File.Exists(CheckedPath(key));
                if (absent) missing.Add(new(document, key));
                return key;
            });
        }
        return missing.OrderBy(item => item.Document, StringComparer.Ordinal).ThenBy(item => item.Reference, StringComparer.Ordinal).ToArray();
    }

    private List<(string File, string Before, string After)> PlanMove(string key, string destination, Guid id)
    {
        var edits = new List<(string, string, string)>();
        foreach (var file in ReferenceDocuments())
        {
            var before = Workspace.Read(file);
            var replacement = file.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase)
                ? GuidPrefix + id.ToString("D") : destination;
            var after = VisitDocument(file, before, value => value == key ? replacement : value);
            if (after != before) edits.Add((file, before, after));
        }
        foreach (var (name, table) in TablesNaming(key))
            edits.Add((CheckedPath(name), Workspace.Read(CheckedPath(name)), MoveInTable(name, table, key, destination)));
        return edits;
    }

    private static string VisitDocument(string file, string text, Func<string, string> visit) =>
        IsDialogue(file) ? VisitVoices(text, visit) : VisitReferences(text, visit);

    // Only fields that carry asset keys participate. Names, labels and node IDs are opaque.
    private static string VisitReferences(string json, Func<string, string> visit)
    {
        var root = JsonNode.Parse(json) ?? throw new InvalidDataException("Empty asset document.");
        var changed = false;
        Walk(root, "");
        return changed ? root.ToJsonString(Formatted) : json;

        void Walk(JsonNode node, string parent)
        {
            if (node is JsonArray list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is JsonObject item) Walk(item, parent);
                    else if (parent is "extraAssets" or "clips" or "tables" or "fonts" && list[i] is JsonValue value && value.TryGetValue<string>(out var key))
                    {
                        var updated = visit(key);
                        if (updated != key) { list[i] = updated; changed = true; }
                    }
                }
                return;
            }
            if (node is not JsonObject obj) return;
            foreach (var (field, child) in obj.ToArray())
            {
                if (field == "behaviourFields") { WalkScriptFields(child as JsonObject); continue; }
                // The fields of a task or a condition of a graph.
                if (field == "fields" && child is JsonObject values) { WalkFields(values); continue; }
                if (child is JsonObject or JsonArray) { Walk(child, field); continue; }
                if (child is not JsonValue value || !value.TryGetValue<string>(out var key) || key.Length == 0) continue;
                var updated = (parent, field) switch
                {
                    ("meshRenderer", "mesh" or "material") when key.StartsWith("glb:", StringComparison.Ordinal)
                        && key.IndexOf('#') is var end && end > 4 => "glb:" + visit(key[4..end]) + key[end..],
                    (MaterialRemapField, _) => visit(key),
                    ("meshRenderer", "material") when key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal) =>
                        MaterialAssets.Prefix + visit(key[MaterialAssets.Prefix.Length..]),
                    ("", "parent") when ProjectAssets.IsMaterial(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    ("overrides", "albedo" or "emissiveMap" or "normalMap" or "metallicRoughnessMap" or "occlusionMap") or
                    ("surface" or "", "albedo" or "emissiveMap" or "normalMap" or "clearCoatNormalMap" or
                        "metallicRoughnessMap" or "occlusionMap" or "heightMap" or "toonRamp") or
                    ("water", "flowMap" or "normalMap") or ("animator" or "prefab", "asset") or ("animator", "controller") or ("", "previewModel") or
                    ("dialogue", "asset") or ("subtitles", "track") or ("steps", "dialogue" or "voice") or
                    ("path", "module") or ("audio", "clip") or ("video", "file") or
                    ("particles" or "trail" or "layers", "texture") or
                    ("layers", "normalMap" or "roughnessMap" or "occlusionMap" or "heightMap") or ("decal" or "impactDecal", "albedoTexture" or "normalTexture") or
                    ("sprite", "texture" or "normalMap" or "emissionMap") or ("", "emissionMap") or ("spriteRig", "rig" or "texture") or ("light2D", "cookie") or ("tilemap", "tileset") or ("", "texture") or
                    ("projector" or "areaLight", "image") or ("widget", "image" or "skin") or ("spotLight", "cookie") or
                    ("postVolume" or "postProcessing", "lut") or ("photoMode", "logo") or
                    ("paint", "source") or ("rendering", "skybox" or "skyboxKey") or ("landscape", "heightmap") or ("stamp", "image") or
                    ("build", "icon" or "splash") or ("", "inputMap") => visit(key),
                    ("surface" or "", "shader") when IsShaderAsset(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    // The text values of a custom shader are its images.
                    ("shaderParameters", _) => visit(key),
                    ("sounds", "clip") => visit(key),
                    // Anything else here is a preset or a name that a script registers.
                    ("weather" or "weatherRegion" or "entries", "profile") when IsWeatherProfile(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    ("pointLight" or "spotLight", "profile") when !LightProfile.IsBuiltIn(key) => visit(key),
                    ("breakable", "interiorMaterial") when key.StartsWith("glb:", StringComparison.Ordinal)
                        && key.IndexOf('#') is var end && end > 4 => "glb:" + visit(key[4..end]) + key[end..],
                    ("breakable", "interiorMaterial") when key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal) =>
                        MaterialAssets.Prefix + visit(key[MaterialAssets.Prefix.Length..]),
                    // Anything else here is a name that a script registers.
                    ("breakable", "fracture") when IsFracture(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    // A clip of another character, by the model it is in.
                    ("animator" or "points" or "states" or "steps", "clip") or ("layers", "motion") or ("characterRagdoll", "faceUpClip" or "faceDownClip")
                        => VisitClip(key),
                    ("settings", "avatar") => visit(key),
                    ("", "model") when IsModel(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    ("characterRagdoll", "profile") when IsRagdoll(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    ("stateMachine" or "behaviourTree", "graph") when IsGraph(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    ("", "impactPrefab" or "breakPrefab" or "footstepPrefab") or ("responses", "prefab") => visit(key),
                    // Anything else here is a name that a script registers.
                    ("body" or "colliders" or "tiles" or "layers" or "breakable", "surface") or ("responses", "a" or "b")
                        when ProjectAssets.IsSurfaceType(key) || key.StartsWith(GuidPrefix, StringComparison.Ordinal) => visit(key),
                    ("pointLight", "cookie") => string.Join(';', key.Split(';').Select(visit)),
                    _ => key,
                };
                if (updated != key) { obj[field] = updated; changed = true; }
            }
        }

        string VisitClip(string name) => AnimationLibrary.Split(name) is var (model, clip) && (IsModel(model) || model.StartsWith(GuidPrefix, StringComparison.Ordinal))
            ? $"{visit(model)}#{clip}" : name;

        void WalkScriptFields(JsonObject? behaviours)
        {
            foreach (var fields in behaviours?.Select(entry => entry.Value).OfType<JsonObject>() ?? []) WalkFields(fields);
        }

        void WalkFields(JsonObject fields)
        {
            foreach (var (field, content) in fields.ToArray())
            {
                // A task that plays an animation names a clip of another character as text.
                if (content is JsonValue text && text.TryGetValue<string>(out var clip))
                {
                    var moved = VisitClip(clip);
                    if (moved != clip) { fields[field] = moved; changed = true; }
                }
                if (content is not JsonObject reference) continue;
                if (reference[ScriptValue.AssetKey] is not JsonValue value || !value.TryGetValue<string>(out var key) || key.Length == 0) continue;
                var updated = visit(key);
                if (updated != key) { reference[ScriptValue.AssetKey] = updated; changed = true; }
            }
        }
    }
}
