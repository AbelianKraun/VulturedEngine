using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The report and the import settings of a model asset, and the dialog that shows both before an import.</summary>
internal sealed partial class EditorApp
{
    private const string ModelImportDialog = "Import model";

    /// <summary>A report read off the UI thread, for one file and one set of settings.</summary>
    private sealed record ModelReading(string File, ModelImportSettings Settings, Task<ModelReport> Task);

    private readonly Queue<string> _modelImports = [];
    private ModelImportSettings _modelImportDraft = ModelImportSettings.ForNewFiles;
    /// <summary>Why the last press of Import did not work. The dialog stays open with its settings.</summary>
    private string? _modelImportError;
    private ModelReading? _modelReading;
    private (string File, ModelReport Report)? _modelReport;

    /// <summary>The report of a file, or the last one while a change to the settings is being read.</summary>
    private ModelReport? ReadModelReport(string file, ModelImportSettings settings, Func<ModelReport> read, out string? error)
    {
        error = null;
        if (_modelReading is not { } reading || (reading.File != file || !ReferenceEquals(reading.Settings, settings)) && reading.Task.IsCompleted)
            _modelReading = reading = new(file, settings, Task.Run(read));
        if (reading.File == file && reading.Task.IsCompleted)
        {
            if (reading.Task.IsCompletedSuccessfully) _modelReport = (file, reading.Task.Result);
            else error = reading.Task.Exception!.GetBaseException().Message;
        }
        return _modelReport is { } report && report.File == file ? report.Report : null;
    }

    private void DrawModelAsset(string key)
    {
        var draft = _importDraft!.Model ?? _defaultModelImport;
        var report = ReadModelReport(key, draft, () => _assets.ReportModel(key, draft), out var error);
        DrawModelReport(report, error);
        EditorWidgets.Section(EditorIcon.Settings, "Model import");
        var edited = DrawModelSettings(draft, report);
        if (!ReferenceEquals(edited, draft)) _importDraft = _importDraft with { Model = edited };
        DrawModelAvatar(key);
    }

    private static readonly ModelImportSettings _defaultModelImport = new();

    private void DrawModelImportDialog()
    {
        if (_modelImports.TryPeek(out var source) && !ImGui.IsPopupOpen(ModelImportDialog))
        {
            _modelImportDraft = ModelImportSettings.ForNewFiles;
            _modelImportError = null;
            ImGui.OpenPopup(ModelImportDialog);
        }
        if (source is null || !ImGui.IsPopupOpen(ModelImportDialog)) return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(560, 760) * Scale, display - new Vector2(24 * Scale)));
        ImGui.SetNextWindowPos(display / 2, ImGuiCond.Appearing, new(.5f));
        if (!EditorWidgets.BeginPopupModal(ModelImportDialog, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings)) return;
        var draft = _modelImportDraft;
        var report = ReadModelReport(source, draft, () => _assets.ReportModelFile(source, draft), out var error);
        var footer = ImGui.GetFrameHeightWithSpacing() + 8 * Scale;
        if (_modelImportError is not null)
            footer += ImGui.CalcTextSize(_modelImportError, false, ImGui.GetContentRegionAvail().X).Y + ImGui.GetStyle().ItemSpacing.Y;
        if (ImGui.BeginChild("##modelImport", new(0, -footer)))
        {
            EditorWidgets.WrappedText(source);
            DrawModelReport(report, error);
            EditorWidgets.Section(EditorIcon.Settings, "Import settings");
            _modelImportDraft = DrawModelSettings(draft, report);
        }
        ImGui.EndChild();
        if (_modelImportError is not null) EditorWidgets.ErrorText(_modelImportError);
        if (EditorWidgets.Dialog("Import", EditorTone.Positive, report is not null && error is null))
        {
            try
            {
                ImportFileNow(source, _modelImportDraft);
                _modelImports.Dequeue();
                ImGui.CloseCurrentPopup();
            }
            catch (Exception failure) when (failure is not OutOfMemoryException) { _modelImportError = failure.GetBaseException().Message; }
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog())
        {
            _modelImports.Dequeue();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static void DrawModelReport(ModelReport? report, string? error)
    {
        EditorWidgets.Section(EditorIcon.List, "Report");
        if (error is not null) EditorWidgets.ErrorText(error);
        if (report is null)
        {
            if (error is null) EditorWidgets.EmptyState("Reading the model…");
            return;
        }
        var size = report.Size;
        EditorWidgets.WrappedText(FormattableString.Invariant($"{report.Triangles:N0} triangles · {report.Vertices:N0} vertices · {report.Nodes} nodes"));
        EditorWidgets.WrappedText(FormattableString.Invariant($"{size.X:0.###} × {size.Y:0.###} × {size.Z:0.###} m"));
        EditorWidgets.WrappedText($"{Bytes(report.GpuBytes)} of video memory: {Bytes(report.GeometryBytes)} geometry, {Bytes(report.TextureBytes)} textures");
        if (report.Compression.Length > 0) EditorWidgets.WrappedText($"Compressed in the file: {string.Join(", ", report.Compression)}");
        if (report.Colliders is { } colliders)
            EditorWidgets.WrappedText($"{colliders.Count} {ComponentEditing.FieldLabel(colliders.Shape.ToString()).ToLowerInvariant()} colliders in {(colliders.OneBody ? "one body" : "a body each")}");
        foreach (var note in report.Notes)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, note.Kind == ModelNoteKind.Warning ? EditorPalette.Warning : EditorPalette.Muted);
            EditorWidgets.WrappedText(note.Message);
            ImGui.PopStyleColor();
        }
        Group(EditorIcon.Box, "Meshes", report.Meshes, mesh => FormattableString.Invariant($"{mesh.Name}: {mesh.Triangles:N0} triangles, {mesh.Vertices:N0} vertices")
            + (mesh.LodTriangles.Length > 0 ? $", levels of detail with {string.Join(", ", mesh.LodTriangles.Select(count => count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)))} triangles" : "")
            + (mesh.Parts > 1 ? $", {mesh.Parts} parts" : "") + (mesh.VertexColors ? ", vertex colors" : "") + (mesh.SecondUv ? ", second UV" : "")
            + (mesh.MorphTargets > 0 ? $", {mesh.MorphTargets} morph targets" : ""));
        Group(EditorIcon.Palette, "Materials", report.Materials, material => material.Name + (material.Asset is null ? "" : $" → {material.Asset}")
            + (material.AlphaMode == AlphaMode.Opaque ? "" : $", {material.AlphaMode.ToString().ToLowerInvariant()}") + (material.DoubleSided ? ", double sided" : "")
            + string.Concat(material.Layers.Select(layer => ", " + layer)));
        Group(EditorIcon.Image, "Textures", report.Textures, texture => $"{texture.Name}: {texture.Width} × {texture.Height}, {Bytes(texture.GpuBytes)}");
        Group(EditorIcon.Bone, "Skeletons", report.Skeletons, skeleton => $"{skeleton.Name}: {skeleton.Bones} bones");
        Group(EditorIcon.Film, "Clips", report.Clips, clip => FormattableString.Invariant($"{clip.Name}: {clip.Duration:0.##} s, {clip.Channels} channels{(clip.Loop ? "" : ", plays once")}"));
        Group(EditorIcon.Layers, "Variants", report.Variants, variant => variant);
        Group(EditorIcon.Camera, "Cameras", report.Cameras, camera => camera);
        Group(EditorIcon.Lightbulb, "Lights", report.Lights, light => light);

        static void Group<T>(EditorIcon icon, string label, T[] items, Func<T, string> describe)
        {
            if (items.Length == 0 || !EditorWidgets.TreeSection(icon, $"{label} ({items.Length})###report{label}")) return;
            foreach (var item in items) EditorWidgets.WrappedText(describe(item));
            ImGui.TreePop();
        }

        static string Bytes(long bytes) => bytes < 1024 * 1024
            ? FormattableString.Invariant($"{bytes / 1024f:0.#} KB") : FormattableString.Invariant($"{bytes / (1024f * 1024):0.#} MB");
    }

    /// <summary>The fields of the settings. Returns <paramref name="settings"/> itself when nothing changed.</summary>
    private ModelImportSettings DrawModelSettings(ModelImportSettings settings, ModelReport? report)
    {
        var scale = settings.Scale;
        if (EditorWidgets.DragFloat("Scale", ref scale, 0.01f, 1e-6f, 1e6f, "%.4g") && scale > 0) settings = settings with { Scale = scale };
        var unit = settings.Unit;
        if (EnumCombo("Unit", ref unit)) settings = settings with { Unit = unit };
        ImGui.SetItemTooltip("The length of one unit in the file. glTF says meters; many exporters write centimeters.");
        var up = settings.Up;
        if (AxisCombo("Up axis", ref up)) settings = settings with { Up = up, Forward = Other(up, settings.Forward) };
        var forward = settings.Forward;
        if (AxisCombo("Forward axis", ref forward)) settings = settings with { Forward = forward, Up = Other(forward, settings.Up) };
        ImGui.SetItemTooltip("The axis the model faces along in the file. It becomes +Z.");
        var hierarchy = settings.Hierarchy;
        if (EnumCombo("Hierarchy", ref hierarchy)) settings = settings with { Hierarchy = hierarchy };
        ImGui.SetItemTooltip("Merge makes one object with a part per material. Skinned, animated and morphed models keep their nodes.");

        var normals = settings.Normals;
        if (EnumCombo("Normals", ref normals)) settings = settings with { Normals = normals };
        if (settings.Normals == ModelVectors.Calculate)
        {
            var angle = settings.SmoothingAngle;
            if (EditorWidgets.DragFloat("Smoothing angle (°)", ref angle, 0.5f, 0, 180)) settings = settings with { SmoothingAngle = angle };
        }
        else
        {
            var tangents = settings.Tangents;
            if (EnumCombo("Tangents", ref tangents)) settings = settings with { Tangents = tangents };
        }
        settings = settings with
        {
            Weld = Check("Weld vertices", settings.Weld, "Joins vertices that hold the same data."),
            OptimizeOrder = Check("Optimize order", settings.OptimizeOrder, "Orders triangles and vertices for the GPU's caches."),
            GenerateLightmapUvs = Check("Lightmap UVs", settings.GenerateLightmapUvs, "Unwraps the UV set the lightmap baker uses instead of taking the file's."),
            ImportAnimations = Check("Animations", settings.ImportAnimations),
            ImportCameras = Check("Cameras", settings.ImportCameras, "Adds a Camera component to the file's cameras. They are not the main camera."),
            ImportLights = Check("Lights", settings.ImportLights, "Adds light components for the file's KHR_lights_punctual lights."),
        } is var next && next == settings ? settings : next;
        var levels = settings.LodLevels;
        if (EditorWidgets.DragInt("Levels of detail", ref levels, 0.05f, 0, MeshLodSettings.MaxLevels))
            settings = settings with { LodLevels = Math.Clamp(levels, 0, MeshLodSettings.MaxLevels) };
        ImGui.SetItemTooltip("Simplified versions of each mesh, drawn while it is small in the picture. The report shows their triangles. Weld vertices helps a mesh whose triangles share none.");
        if (settings.LodLevels > 0)
        {
            var (reduction, deviation) = (settings.LodReduction * 100, settings.LodMaxDeviation * 100);
            if (EditorWidgets.DragFloat("Triangles per level (%)", ref reduction, 0.5f, MeshLodSettings.MinReduction * 100, MeshLodSettings.MaxReduction * 100, "%.0f"))
                settings = settings with { LodReduction = Math.Clamp(reduction / 100, MeshLodSettings.MinReduction, MeshLodSettings.MaxReduction) };
            ImGui.SetItemTooltip("The share of its triangles that each level keeps of the one before it.");
            if (EditorWidgets.DragFloat("Largest deviation (%)", ref deviation, 0.05f, MeshLodSettings.MinError * 100, MeshLodSettings.MaxError * 100, "%.2f"))
                settings = settings with { LodMaxDeviation = Math.Clamp(deviation / 100, MeshLodSettings.MinError, MeshLodSettings.MaxError) };
            ImGui.SetItemTooltip("How far a level's surface may be from the full mesh, as a share of the mesh's size. No further levels are made past it.");
        }

        var collider = settings.Collider;
        if (EnumCombo("Colliders", ref collider)) settings = settings with { Collider = collider };
        ImGui.SetItemTooltip("The static collider each mesh gets when the model is added to a scene. Convex pieces splits a mesh into hulls that follow it. Models already in a scene keep theirs.");
        var oneBody = settings.OneBody;
        if (settings.Collider != ModelCollider.None && EditorWidgets.CheckProperty("One body", ref oneBody)) settings = settings with { OneBody = oneBody };
        ImGui.SetItemTooltip("One Physics body on the model's root, made of the colliders of its meshes, instead of a body for each mesh. It can then move as a whole.");
        var materials = settings.Materials;
        if (EnumCombo("Materials", ref materials)) settings = settings with { Materials = materials };
        ImGui.SetItemTooltip("Use existing draws a project material with the name of the file's material, where there is one.");
        settings = DrawMaterialRemap(settings, report);
        return settings.ImportAnimations ? DrawModelClips(settings, report) : settings;

        // The two axes cannot be the same line.
        static ModelAxis Other(ModelAxis changed, ModelAxis other) => (int)changed / 2 != (int)other / 2 ? other
            : (int)changed / 2 == 1 ? ModelAxis.PositiveZ : ModelAxis.PositiveY;

        static bool AxisCombo(string label, ref ModelAxis current)
        {
            if (!EditorWidgets.BeginCombo(label, Name(current))) return false;
            var previous = current;
            foreach (var axis in Enum.GetValues<ModelAxis>())
                if (EditorWidgets.SelectionRow(Name(axis), axis == current)) current = axis;
            ImGui.EndCombo();
            return current != previous;

            static string Name(ModelAxis axis) => $"{((int)axis % 2 == 0 ? '+' : '-')}{"XYZ"[(int)axis / 2]}";
        }

        static bool Check(string label, bool value, string? tooltip = null)
        {
            EditorWidgets.CheckProperty(label, ref value);
            if (tooltip is not null) EditorWidgets.SetItemTooltip(tooltip);
            return value;
        }
    }

    private ModelImportSettings DrawMaterialRemap(ModelImportSettings settings, ModelReport? report)
    {
        var names = (report?.Materials.Select(material => material.Name) ?? []).Union(settings.MaterialRemap?.Keys ?? Enumerable.Empty<string>()).Distinct().ToArray();
        if (settings.Materials == ModelMaterials.None || names.Length == 0) return settings;
        if (!EditorWidgets.TreeSection(EditorIcon.Palette, $"Replace materials ({settings.MaterialRemap?.Count ?? 0})###remap")) return settings;
        foreach (var name in names)
        {
            var asset = settings.MaterialRemap?.GetValueOrDefault(name);
            if (!PickAsset($"{name}##remap{name}", "From the file", ref asset, _assets.ListMaterials())) continue;
            var remap = new Dictionary<string, string>(settings.MaterialRemap ?? []);
            if (asset is null) remap.Remove(name);
            else remap[name] = asset;
            settings = settings with { MaterialRemap = remap.Count == 0 ? null : remap };
        }
        ImGui.TreePop();
        return settings;
    }

    private ModelImportSettings DrawModelClips(ModelImportSettings settings, ModelReport? report)
    {
        var sources = report?.SourceClips ?? [];
        if (sources.Length == 0 && settings.Clips is null) return settings;
        var bone = settings.RootBone ?? "";
        if (EditorWidgets.InputText("Root bone", ref bone, 256)) settings = settings with { RootBone = string.IsNullOrWhiteSpace(bone) ? null : bone };
        ImGui.SetItemTooltip("The bone whose motion is the root motion. Empty takes the topmost joint.");
        if (!EditorWidgets.TreeSection(EditorIcon.Film, $"Clips ({(settings.Clips is { } listed ? listed.Length.ToString() : "all")})###clips")) return settings;
        if (settings.Clips is not { } clips)
        {
            EditorWidgets.EmptyState("Every animation of the file is imported and loops.");
            if (EditorWidgets.Action("Choose clips"))
                settings = settings with { Clips = [.. sources.Select(clip => new ModelClip(clip.Name))] };
            ImGui.TreePop();
            return settings;
        }
        var next = new List<ModelClip>(clips);
        var remove = -1;
        for (var index = 0; index < clips.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Film, $"{clips[index].Name}###clip"))
            {
                var clip = clips[index];
                var name = clip.Name;
                if (CommitText("Name", ref name) && NameFits("clip", name, clips.Select(other => other.Name)))
                    // A renamed clip still comes from the animation it had.
                    clip = clip with { Name = name, Source = clip.Source ?? clip.Name };
                if (EditorWidgets.BeginCombo("Animation", clip.Source ?? clip.Name))
                {
                    foreach (var source in sources)
                        if (EditorWidgets.SelectionRow(source.Name, source.Name == (clip.Source ?? clip.Name))) clip = clip with { Source = source.Name, Start = 0, End = 0 };
                    ImGui.EndCombo();
                }
                var length = sources.FirstOrDefault(source => source.Name == (clip.Source ?? clip.Name))?.Duration ?? 0;
                var (start, end) = (clip.Start, clip.End == 0 ? length : clip.End);
                if (EditorWidgets.DragFloat("Start (s)", ref start, 0.01f, 0, MathF.Max(0, end - 0.01f))) clip = clip with { Start = Math.Clamp(start, 0, MathF.Max(0, end - 0.01f)) };
                if (EditorWidgets.DragFloat("End (s)", ref end, 0.01f, clip.Start + 0.01f, MathF.Max(length, clip.Start + 0.01f)))
                    clip = clip with { End = end >= length ? 0 : MathF.Max(end, clip.Start + 0.01f) };
                var (loop, motion, vertical) = (clip.Loop, clip.RootMotion, clip.RootMotionVertical);
                if (EditorWidgets.CheckProperty("Loop", ref loop)) clip = clip with { Loop = loop };
                if (EditorWidgets.CheckProperty("Root motion", ref motion)) clip = clip with { RootMotion = motion };
                ImGui.SetItemTooltip("An Animator that starts with this clip moves its object with the root bone. Set when the model is added to a scene.");
                if (motion && EditorWidgets.CheckProperty("Root motion up and down", ref vertical)) clip = clip with { RootMotionVertical = vertical };
                if (EditorWidgets.Action("Remove clip", EditorTone.Danger)) remove = index;
                next[index] = clip;
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (remove >= 0) next.RemoveAt(remove);
        if (sources.Length > 0 && EditorWidgets.Action("Add clip"))
        {
            var name = sources[0].Name;
            for (var number = 2; next.Any(clip => clip.Name == name); number++) name = $"{sources[0].Name} {number}";
            next.Add(new(name, sources[0].Name));
        }
        ImGui.SameLine();
        var all = EditorWidgets.Action("Import all");
        ImGui.TreePop();
        return all ? settings with { Clips = null } : next.SequenceEqual(clips) ? settings : settings with { Clips = [.. next] };
    }

    /// <summary>The variant picker of a model in the scene, for the node and those below it.</summary>
    private void DrawModelVariant(Node node)
    {
        if (_modelVariants is not { } known || known.Node != node.Id || known.Edit != _history.Version)
            _modelVariants = known = (node.Id, _history.Version, FindVariants());
        if (known.Variants.Length == 0) return;
        var current = ModelVariants.Current(node);
        if (!EditorWidgets.BeginCombo("Material variant", current ?? "Default")) return;
        foreach (var variant in (string?[])[null, .. known.Variants])
            if (EditorWidgets.SelectionRow(variant ?? "Default", variant == current) && variant != current)
                Try(() => Mutate($"Set the variant of {node.Name}", () =>
                {
                    ModelVariants.Set(node, variant, VariantsOf);
                    BindEdited();
                }, nodes: [.. SceneEditing.Traverse(node)]));
        ImGui.EndCombo();

        string[] FindVariants()
        {
            try { return ModelVariants.List(node, VariantsOf); }
            // The Problems list names a model that does not import.
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ArgumentException) { return []; }
        }
    }

    // Reading a large model takes a good part of a second, and the picker asks again after every edit of the scene.
    private IReadOnlyList<string> VariantsOf(string asset) =>
        _variantNames.TryGetValue(asset, out var names) ? names : _variantNames[asset] = _assets.Read(asset).Variants;

    private readonly Dictionary<string, IReadOnlyList<string>> _variantNames = new(StringComparer.Ordinal);
    private (Guid Node, long Edit, string[] Variants)? _modelVariants;
}
