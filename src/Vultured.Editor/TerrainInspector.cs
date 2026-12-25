using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed class TerrainEdit(Scene scene)
{
    private LandscapeSettings? _pending;
    public Scene Owner { get; } = scene;
    public LandscapeSettings Value => _pending ?? Owner.Landscape!;
    public string? Error { get; private set; }
    public bool Changed { get; private set; }

    public void Update(LandscapeSettings value)
    {
        if (value == Value) return;
        _pending = value;
        Error = null;
        Changed = true;
    }

    public void Revert()
    {
        _pending = null;
        Changed = false;
        Error = null;
    }

    public void Commit(ProjectAssets assets, Action<LandscapeSettings> apply)
    {
        if (!Changed || _pending is null || Owner.Landscape is not { } current) return;
        Changed = false;
        var settings = _pending with { Brushes = current.Brushes, Holes = current.Holes, Scatter = current.Scatter, Sculpt = current.Sculpt, EditLayers = current.EditLayers };
        if (settings != current)
        {
            try
            {
                var editing = new LandscapeEditing(assets);
                editing.Validate(settings);
                settings = editing.Fit(settings);
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = error.Message;
                return;
            }
            apply(settings);
        }
        Revert();
    }
}

internal sealed partial class EditorApp
{
    private TerrainEdit? _terrainEdit;
    private readonly SceneBrushes _brushes = new();
    private int _paintLayer;
    private bool _squareHole;
    private string _scatterSource = "Bush";
    private float _brushRadius = 3;
    private float _brushStrength = 0.45f;
    private float _brushFalloff = 0.6f;
    private Vector2? _lastPaint;

    private void FinishTerrainEdit(bool active)
    {
        if (_terrainEdit is not { } edit) return;
        if (edit.Owner != _editScene || _editScene.Landscape is null)
        {
            _terrainEdit = null;
            _brushes.LeaveTerrain();
            _lastPaint = null;
            _ramp = null;
            (_resizeSamples, _resizeSize) = (0, 0);
            return;
        }
        if (edit.Changed && !active && Editing)
            Try(() => edit.Commit(_assets, settings => SetTerrain("Edit terrain", settings)));
    }

    private void SetTerrain(string action, LandscapeSettings? settings) => MutateSettings(action, () =>
    {
        _editScene.Landscape = settings;
        _graphics.ApplyTerrain(_editScene);
    });

    private void DrawTerrainInspector()
    {
        FinishTerrainEdit(ImGui.IsAnyItemActive());
        if (_editScene.Landscape is null)
        {
            if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add terrain")) Try(() => SetTerrain("Add terrain", new()));
            return;
        }
        var edit = _terrainEdit ??= new(_editScene);
        if (edit.Error is { } issue)
        {
            EditorWidgets.ErrorText(issue);
            if (EditorWidgets.Action("Revert invalid values")) edit.Revert();
        }
        ImGui.BeginGroup();
        var draft = edit.Value;
        var heightmap = draft.Heightmap;
        PickAsset("Heightmap", "Procedural", ref heightmap,
            _assetFiles.Where(key => key.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
        var (samples, seed, size, height, baseHeight) = (draft.Samples, draft.Seed, draft.Size, draft.Height, draft.BaseHeight);
        if (heightmap is null) EditorWidgets.InputInt("Samples", ref samples);
        EditorWidgets.InputInt("Terrain seed", ref seed);
        EditorWidgets.DragFloat("Terrain size (m)", ref size, 1, 1, 100000);
        EditorWidgets.DragFloat("Terrain height (m)", ref height, 0.1f, 0, 100000);
        EditorWidgets.DragFloat("Base height (m)", ref baseHeight, 0.1f);
        var erosion = draft.Erosion;
        var enableErosion = erosion is not null;
        if (EditorWidgets.CheckProperty("Terrain erosion", ref enableErosion)) erosion = enableErosion ? new() : null;
        if (erosion is not null && EditorWidgets.TreeSection(EditorIcon.Mountain, "Erosion settings"))
        {
            var (iterations, incision, deposition, talus, thermal) = erosion;
            EditorWidgets.DragInt("Iterations", ref iterations, 1, 1, 128);
            EditorWidgets.DragFloat("Stream incision", ref incision, 0.01f, 0, 1);
            EditorWidgets.DragFloat("Sediment deposition", ref deposition, 0.01f, 0, 1);
            EditorWidgets.DragFloat("Talus angle (°)", ref talus, 0.5f, 0, 90);
            EditorWidgets.DragFloat("Thermal rate", ref thermal, 0.01f, 0, 1);
            erosion = new(iterations, incision, deposition, talus, thermal);
            ImGui.TreePop();
        }
        var overrideSnow = draft.SnowLine.HasValue;
        var snowLine = draft.SnowLine ?? baseHeight + height * 0.75f;
        var snowSlope = draft.SnowMaxSlopeDegrees;
        var alpine = draft.Options.AlpineMaterials;
        EditorWidgets.CheckProperty("Alpine materials", ref alpine);
        EditorWidgets.CheckProperty("Override snow line", ref overrideSnow);
        if (overrideSnow) EditorWidgets.DragFloat("Snow altitude (m)", ref snowLine, 0.5f, -100000, 200000);
        EditorWidgets.DragFloat("Snow max slope (°)", ref snowSlope, 0.5f, 0, 90);
        var (chunk, splat, lod, layerSide) = (draft.Options.ChunkCells, draft.Options.SplatResolution, draft.Options.LodDistance, draft.Options.LayerResolution);
        if (EditorWidgets.TreeSection(EditorIcon.Mountain, "Terrain resolution"))
        {
            EditorWidgets.InputInt("Cells per chunk", ref chunk);
            EditorWidgets.InputInt("Splat resolution", ref splat);
            EditorWidgets.DragFloat("LOD distance (m)", ref lod, 1, 0.1f, 100000);
            EditorWidgets.InputInt("Layer image size", ref layerSide);
            ImGui.SetItemTooltip("Pixels per side that all layers share on the GPU. 0 takes the largest image.");
            ImGui.TreePop();
        }
        var (collision, conifers, broadleaves, bushes) = (draft.Collision, draft.Conifers, draft.Broadleaves, draft.Bushes);
        EditorWidgets.CheckProperty("Heightfield collision", ref collision);
        var wide = ImGui.GetContentRegionAvail().X >= 265 * Scale;
        EditorWidgets.Toggle("Conifers", ref conifers);
        if (wide) ImGui.SameLine();
        EditorWidgets.Toggle("Broadleaves", ref broadleaves);
        if (wide) ImGui.SameLine();
        EditorWidgets.Toggle("Bushes", ref bushes);
        var grass = draft.Grass;
        var enableGrass = grass is not null;
        if (EditorWidgets.CheckProperty("Grass blades", ref enableGrass))
            grass = enableGrass ? new GrassSettings { GpuDriven = true, Density = 48 } : null;
        if (grass is not null)
        {
            var (density, distance, layer) = (grass.Density, grass.MaxDistance, grass.Layer);
            EditorWidgets.DragFloat("Grass density", ref density, 0.2f, 0, 128);
            EditorWidgets.DragFloat("Grass distance (m)", ref distance, 1, 25, 1000);
            LayerCombo("Grass layer", ref layer, draft);
            grass = grass with { Density = density, MaxDistance = distance, Layer = layer };
            if (EditorWidgets.TreeSection(EditorIcon.Mountain, "Grass field settings"))
            {
                grass = DrawGrassFieldSettings(grass);
                ImGui.TreePop();
            }
        }
        if (EditorWidgets.TreeSection(EditorIcon.Mountain, "Layers"))
        {
            var arranged = DrawTerrainLayers(draft);
            ImGui.TreePop();
            if (ReferenceEquals(arranged, _editScene.Landscape) && !ReferenceEquals(arranged, draft))
            {
                ImGui.EndGroup();
                return;
            }
            draft = arranged;
        }
        edit.Update(draft with
        {
            Heightmap = heightmap, Samples = samples, Seed = seed, Size = size, Height = height, BaseHeight = baseHeight,
            Erosion = erosion, SnowLine = overrideSnow ? snowLine : null, SnowMaxSlopeDegrees = snowSlope,
            Options = draft.Options with { ChunkCells = chunk, SplatResolution = splat, LodDistance = lod, AlpineMaterials = alpine, LayerResolution = layerSide },
            Collision = collision, Conifers = conifers, Broadleaves = broadleaves, Bushes = bushes, Grass = grass,
        });
        ImGui.EndGroup();
        FinishTerrainEdit(ImGui.IsItemActive());
        if (_editScene.Landscape is not { } current) return;
        if (EditorWidgets.Toolbar(EditorIcon.LocateFixed, "Frame terrain"))
        {
            var offset = current.Size * 0.52f;
            _viewCamera.Position = new(offset, current.BaseHeight + current.Height + offset * 0.55f, offset);
            _viewCamera.LookAt(new(0, current.BaseHeight + current.Height / 2, 0));
        }
        DrawEditLayers(current);
        if (_editScene.Landscape is not { } layered) return;
        current = layered;
        DrawTerrainBrush(current);
        DrawTerrainSculpt(current);
        if (GroundBrushToggle("Scatter foliage or prefab", GroundBrush.Scatter))
        {
            string? source = ProjectAssets.IsPrefab(_scatterSource) ? _scatterSource : $"builtin:{_scatterSource}";
            if (PickAsset("Scatter source", null, ref source, new[] { "builtin:Bush", "builtin:Conifer", "builtin:Broadleaf" }
                .Concat(_assetFiles.Where(ProjectAssets.IsPrefab))) && source is not null)
                _scatterSource = source.StartsWith("builtin:", StringComparison.Ordinal) ? source["builtin:".Length..] : source;
            var brush = current.Scatter ?? new ScatterBrush();
            var (scatterSeed, spacing, density, slope, minScale, maxScale, align) = brush;
            EditorWidgets.InputInt("Scatter seed", ref scatterSeed);
            EditorWidgets.DragFloat("Plant spacing (m)", ref spacing, 0.1f, 0.1f, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Scatter density", ref density, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Maximum slope (°)", ref slope, 0.5f, 0, 90, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Minimum scale", ref minScale, 0.01f, 0.01f, 100, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Maximum scale", ref maxScale, 0.01f, minScale, 100, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.CheckProperty("Align to terrain normal", ref align);
            var revised = new ScatterBrush(scatterSeed, spacing, density, slope, minScale, Math.Max(minScale, maxScale), align);
            if (revised != brush) Try(() => MutateSettings("Scatter settings", () =>
            {
                revised.Validate();
                _editScene.Landscape = current with { Scatter = revised };
            }, mergeUndo: EditorWidgets.ContinuesEdit()));
            ImGui.TextWrapped("Paint with left mouse. Hold Ctrl to erase this source.");
        }
        if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Remove terrain", EditorTone.Danger))
            ImGui.OpenPopup("Remove terrain?");
        if (EditorWidgets.BeginDialog("Remove terrain?", 380))
        {
            ImGui.TextWrapped("Remove terrain and painted layers from this scene?");
            if (EditorWidgets.Dialog("Remove", EditorTone.Danger)) Try(() =>
            {
                SetTerrain("Remove terrain", null);
                FinishTerrainEdit(false);
                ImGui.CloseCurrentPopup();
            });
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog()) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    /// <summary>A checkbox for one use of the terrain brush. Returns whether it is on.</summary>
    private bool GroundBrushToggle(string label, GroundBrush ground)
    {
        var on = _brushes.Ground == ground;
        if (EditorWidgets.CheckProperty(label, ref on)) _brushes.Use(ground, on);
        return on;
    }

    /// <summary>Why the selected edit layer takes no strokes of the brush in hand. Holes and scattered objects belong to no layer.</summary>
    private string? GroundProblem(LandscapeSettings settings) => _brushes.Ground is GroundBrush.Paint or GroundBrush.Sculpt
        ? TerrainPathEditing.BrushProblem(settings, ActiveEditLayer(settings)) : null;

    private static GrassSettings DrawGrassFieldSettings(GrassSettings grass)
    {
        var (gpu, hiZ, debug) = (grass.GpuDriven, grass.OcclusionCulling, grass.ShowLod);
        EditorWidgets.CheckProperty("Generate on GPU", ref gpu);
        if (!gpu) return grass with { GpuDriven = false, MaxInstances = Math.Min(grass.MaxInstances, 600_000) };
        EditorWidgets.CheckProperty("Hi-Z occlusion", ref hiZ);
        EditorWidgets.CheckProperty("Show LOD colors", ref debug);
        var (near, far, transition, full) = (grass.NearLodDistance, grass.FarLodDistance, grass.LodTransition, grass.FullDensityDistance);
        var (wind, gust, recovery) = (grass.WindStrength, grass.GustStrength, grass.RecoveryHalfLife);
        var (width, minHeight, maxHeight) = (grass.BladeWidth, grass.MinBladeHeight, grass.MaxBladeHeight);
        var (weight, slope, budget, seed) = (grass.MinWeight, grass.MaxSlopeDegrees, grass.MaxInstances, grass.Seed);
        EditorWidgets.DragFloat("Near LOD (m)", ref near, 0.5f, 0, grass.MaxDistance);
        EditorWidgets.DragFloat("Far LOD (m)", ref far, 0.5f, near, grass.MaxDistance);
        EditorWidgets.DragFloat("LOD transition (m)", ref transition, 0.2f, 0.01f, 100);
        EditorWidgets.DragFloat("Full density distance (m)", ref full, 1, 0, grass.MaxDistance);
        EditorWidgets.DragFloat("Blade width (m)", ref width, 0.005f, 0.001f, 1);
        EditorWidgets.DragFloat("Min blade height (m)", ref minHeight, 0.01f, 0, maxHeight);
        EditorWidgets.DragFloat("Max blade height (m)", ref maxHeight, 0.01f, minHeight, 10);
        EditorWidgets.DragFloat("Min layer weight", ref weight, 0.01f, 0, 1);
        EditorWidgets.DragFloat("Max slope (°)", ref slope, 0.5f, 0, 90);
        EditorWidgets.DragInt("Blade budget", ref budget, 1000, 1, GrassFieldMath.MaxBlades);
        EditorWidgets.InputInt("Grass seed", ref seed);
        EditorWidgets.DragFloat("Wind strength", ref wind, 0.02f, 0, 4);
        EditorWidgets.DragFloat("Gust strength", ref gust, 0.02f, 0, 2);
        EditorWidgets.DragFloat("Trampling half-life (s)", ref recovery, 0.05f, 0.01f, 60);
        return grass with
        {
            GpuDriven = gpu, OcclusionCulling = hiZ, ShowLod = debug,
            NearLodDistance = near, FarLodDistance = far, LodTransition = transition, FullDensityDistance = full,
            BladeWidth = width, MinBladeHeight = minHeight, MaxBladeHeight = maxHeight, MinWeight = weight,
            MaxSlopeDegrees = slope, MaxInstances = budget, Seed = seed,
            WindStrength = wind, GustStrength = gust, RecoveryHalfLife = recovery,
            ShortGrass = DrawGrassSpecies("Short grass", grass.ShortGrass),
            TallGrass = DrawGrassSpecies("Tall grass", grass.TallGrass),
            Flowers = DrawGrassSpecies("Flowers", grass.Flowers),
        };
    }

    private static GrassSpecies DrawGrassSpecies(string label, GrassSpecies species)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Mountain, label)) return species;
        var (weight, height, color) = species;
        EditorWidgets.DragFloat("Relative weight", ref weight, 0.01f, 0, 10);
        EditorWidgets.DragFloat("Height multiplier", ref height, 0.02f, 0, 4);
        EditorWidgets.ColorEdit3("Linear tip color", ref color);
        ImGui.TreePop();
        return new GrassSpecies(weight, height, color);
    }

    private bool HandleTerrainBrush(bool overView, Vector2 mouse, Vector2 screenSize, Vector2 origin, ImDrawListPtr draw)
    {
        var held = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        if (!held)
        {
            ReleaseTerrainStroke();
            _lastPaint = null;
        }
        if (!Editing || _brushes.Active != SceneBrush.Terrain || !overView || _terrainEdit?.Owner != _editScene ||
            _editScene.Landscape is not { } settings || Renderer.Terrain is not { } terrain)
            return false;
        var ray = _viewCamera.ScreenPointToRay(mouse, screenSize);
        // The hole brush also aims at the ground a hole had, to give it back.
        if (!terrain.Heightfield.Raycast(ray.Origin, ray.Direction, _viewCamera.Far, out var distance, throughHoles: _brushes.Ground != GroundBrush.Holes)) return true;
        var world = ray.GetPoint(distance);
        var point = new Vector2(world.X, world.Z);
        DrawTerrainBrushPreview(terrain.Heightfield, point, origin, screenSize, draw);
        if (GroundProblem(settings) is { } problem)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Report(problem, error: true);
            return true;
        }
        if (_brushes.Ground == GroundBrush.Sculpt)
        {
            Try(() => SculptGround(terrain, world, held));
            return true;
        }
        if (held && (_lastPaint is not { } previous || Vector2.Distance(previous, point) > MathF.Max(_brushRadius * 0.3f, 0.03f)))
        {
            if (_brushes.Ground == GroundBrush.Holes)
            {
                StrokeHole(settings, point);
                return true;
            }
            if (_brushes.Ground == GroundBrush.Scatter)
            {
                var erase = ImGui.GetIO().KeyCtrl;
                Try(() =>
                {
                    Touch(erase ? "Erase scatter" : "Paint scatter", settingsOnly: false);
                    if (erase)
                    {
                        _editScene.EraseScatter(point, _brushRadius, _scatterSource);
                        return;
                    }
                    Func<Node> create = ProjectAssets.IsPrefab(_scatterSource) ? _project.Prefabs.InstanceFactory(_scatterSource)
                        : () => new(_scatterSource) { Components = new() { MeshRenderer = new() { Mesh = "builtin:" + _scatterSource } } };
                    var placed = _editScene.PaintScatter(terrain.Heightfield, point, _brushRadius, _scatterSource, create);
                    try { _graphics.Bind(_editScene, placed); }
                    catch
                    {
                        foreach (var node in placed) _editScene.Root.Remove(node);
                        throw;
                    }
                });
                _lastPaint = point;
                return true;
            }
            var brush = new LandscapeBrush(_paintLayer, point, _brushRadius, _brushStrength, _brushFalloff);
            Try(() =>
            {
                LandscapeEditing.CheckBrush(brush, settings.ActiveLayers.Count);
                Touch("Paint terrain").Apply(TerrainPathEditing.Painted(settings, ActiveEditLayer(settings), brush), () => _graphics.ApplyTerrain(_editScene));
            });
            _lastPaint = point;
        }
        return true;
    }
}
