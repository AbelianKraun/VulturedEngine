using System.Collections.Concurrent;

namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    /// <summary>The import notes of the cooked models read so far, by the path of the cooked file, whose name changes with its content.</summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<ModelNote>> CookedNotes = new(StringComparer.Ordinal);

    /// <summary>What a model file holds and what its import settings, or <paramref name="settings"/> in their place, make of it.</summary>
    public ModelReport ReportModel(string key, ModelImportSettings? settings = null)
    {
        if (!IsModel(key)) throw new ArgumentException("Expected a glTF, GLB or OBJ asset name.");
        var path = CheckedPath(key);
        if (!File.Exists(path)) throw new FileNotFoundException($"Asset '{key}' was not found.");
        return Report(path, key, settings ?? ImportSettings(key).Model ?? new());
    }

    /// <summary>What importing a model file from outside the project would give.</summary>
    public ModelReport ReportModelFile(string path, ModelImportSettings settings)
    {
        if (!IsModel(path)) throw new ArgumentException("Expected a glTF, GLB or OBJ file.");
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException($"The file '{path}' was not found.");
        return Report(path, "", settings);
    }

    private ModelReport Report(string path, string key, ModelImportSettings settings)
    {
        var named = settings.Materials == ModelMaterials.UseExisting ? MaterialsByName(key) : null;
        return ModelReport.Read(path, settings, named is null ? null : name => named.GetValueOrDefault(name));
    }

    private readonly ConcurrentDictionary<string, HashSet<string>> _modelParts = new(StringComparer.Ordinal);

    /// <summary>Whether the model still has the part a mesh or material key names. Merging a hierarchy or reimporting can remove it.</summary>
    internal bool HasModelPart(ModelPartKey key)
    {
        var cooked = Cook(key.Asset);
        if (!_modelParts.TryGetValue(cooked, out var parts))
        {
            parts = new(StringComparer.Ordinal);
            ModelHierarchy.CreateHierarchy(Read(key.Asset), key.Asset, (part, _) => parts.Add(part));
            _modelParts[cooked] = parts;
        }
        return parts.Contains((key with { Variant = null }).ToString());
    }

    /// <summary>Warnings about a model that imports: what its file has that did not come over, and a size that looks wrong.</summary>
    internal IReadOnlyList<string> ModelWarnings(string key)
    {
        var cooked = Cook(key);
        if (!CookedNotes.TryGetValue(cooked, out var notes))
        {
            using var input = File.OpenRead(cooked);
            CookedNotes[cooked] = notes = NativeAssetFile.ReadModelNotes(input);
        }
        return [.. notes.Where(note => note.Kind == ModelNoteKind.Warning).Select(note => note.Message)];
    }

    /// <summary>
    /// The project's materials by file name without extension. Of two with the same name, the one nearest to the model wins:
    /// in its folder, then below it, then the first by path.
    /// </summary>
    private Dictionary<string, string> MaterialsByName(string key)
    {
        var folder = key.Replace('\\', '/') is var path && path.LastIndexOf('/') is >= 0 and var end ? path[..(end + 1)] : "";
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var material in ListMaterials().OrderBy(material => !material.StartsWith(folder, StringComparison.Ordinal) ? 2
                     : material.IndexOf('/', folder.Length) < 0 ? 0 : 1).ThenBy(material => material, StringComparer.Ordinal))
            result.TryAdd(material[(material.LastIndexOf('/') + 1)..^MaterialExtension.Length], material);
        return result;
    }
}
