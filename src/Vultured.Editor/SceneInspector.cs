using System.Numerics;
using ImGuiNET;
using Silk.NET.Input;
using Vultured.Physics;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private ProjectWindow? _windowDraft;
    private string _projectName = "";
    private string _projectVersion = "";
    private string _projectStartup = "";
    private string _projectInput = "";
    private string? _projectInputMap;
    private string _inputMapSearch = "";
    private string _sceneSearch = "";

    private void DrawSceneInspector()
    {
        if (EditingPrefab)
        {
            EditorWidgets.EmptyState("Light, sky and post-processing belong to a scene. A prefab is shown under a neutral light that is not saved.");
            return;
        }
        var any = false;
        if (Section(EditorIcon.Lightbulb, "Sky and clouds", open: true)) DrawEnvironment();
        if (Section(EditorIcon.Image, "Image and post-processing")) DrawPresentation();
        if (Section(EditorIcon.Camera, "Cameras")) DrawCamerasInspector();
        if (Section(EditorIcon.Sparkles, "Ray tracing")) DrawRayPresentation();
        if (Section(EditorIcon.Zap, "Weather and electricity")) DrawWeatherInspector();
        if (Section(EditorIcon.Wind, "Wind")) DrawWindInspector();
        if (_play is null && Section(EditorIcon.Layers, "Timeline and streaming")) DrawSequenceInspector();
        if (_play is null && Section(EditorIcon.Mountain, "Terrain")) DrawTerrainInspector();
        if (Section(EditorIcon.GlassWater, "Fluids")) DrawFluidInspector();
        if (Section(EditorIcon.Sticker, "Decals"))
        {
            var enabled = _editScene.DecalsEnabled;
            if (EditorWidgets.CheckProperty("Enable decals", ref enabled))
                Try(() => MutateSettings("Enable decals", () => _editScene.DecalsEnabled = enabled));
            var budget = _editScene.Decals.Budget;
            DragEdit("dynamic decal budget", EditorWidgets.DragInt("Dynamic decal budget", ref budget, 1, 0, DecalPool.MaxBudget),
                () => _editScene.Decals.Budget = Math.Clamp(budget, 0, DecalPool.MaxBudget));
        }
        if (Section(EditorIcon.Layers, "Surface effects")) DrawSurfaceEffects();
        if (Section(EditorIcon.Mountain, "Ground marks")) DrawGroundMarksInspector();
        if (Section(EditorIcon.Image, "Sprites"))
        {
            var sort = _editScene.Rendering.SpriteSort;
            if (EnumCombo("Sort by", ref sort)) Try(() => MutateSettings("Change sprite sorting", () => _editScene.Rendering.SpriteSort = sort));
            ImGui.SetItemTooltip("Orders sprites of the same sorting layer and order: by distance from the camera, or by height for top-down games.");
            var lighting = _editScene.Rendering.SpriteLighting;
            if (EnumCombo("Lit by", ref lighting)) Try(() => MutateSettings("Change sprite lighting", () => _editScene.Rendering.SpriteLighting = lighting));
            ImGui.SetItemTooltip("What lights the lit sprites: the scene's lights and the 2D lights together, or the 2D lights alone.");
        }
        if (Section(EditorIcon.Layers, "Transparency"))
        {
            var mode = _editScene.Rendering.Transparency;
            if (EnumCombo("Blending", ref mode)) Try(() => MutateSettings("Change transparency", () => _editScene.Rendering.Transparency = mode));
            ImGui.SetItemTooltip("Sorted draws transparent meshes farthest first, by the centre of each one. Weighted blended averages the layers of every pixel, for glass that crosses or lies inside other glass.");
        }
        if (Section(EditorIcon.MirrorRectangular, "Planar reflections"))
        {
            var budget = _editScene.MirrorBudget;
            DragEdit("mirror budget", EditorWidgets.DragInt("Mirrors per frame", ref budget, 1, 0, int.MaxValue),
                () => _editScene.MirrorBudget = Math.Max(0, budget));
        }
        if (Section(EditorIcon.Puzzle, "Debris"))
        {
            var budget = _editScene.DebrisBudget;
            DragEdit("debris budget", EditorWidgets.DragInt("Bodies at once", ref budget, 1, 0, 100000), () => _editScene.DebrisBudget = Math.Max(0, budget));
            ImGui.SetItemTooltip("Pieces that Breakable objects leave behind. Beyond this the oldest fade first.");
        }
        if (Section(EditorIcon.Atom, "2D physics"))
        {
            var gravity = _editScene.Gravity2D;
            DragEdit("2D gravity", EditorWidgets.DragFloat2("Gravity (m/s²)", ref gravity, 0.05f, -1000, 1000, ImGuiSliderFlags.AlwaysClamp), () => _editScene.Gravity2D = gravity);
            ImGui.SetItemTooltip("Pulls Rigid body 2D and Character 2D objects. Set both to 0 for games seen from above.");
        }
        if (Section(EditorIcon.Image, "Reflection probes"))
        {
            var budget = _editScene.Rendering.ReflectionProbeFaceBudget;
            DragEdit("reflection probe budget", EditorWidgets.DragInt("Faces per frame", ref budget, 1, 0, ReflectionProbeQueue.Faces, "%d", ImGuiSliderFlags.AlwaysClamp),
                () => _editScene.Rendering.ReflectionProbeFaceBudget = budget);
            ImGui.SetItemTooltip("How many of the six faces of a new picture are drawn per frame. 0 keeps the pictures there are.");
        }
        if (_play is null && Section(EditorIcon.Atom, "PhysX queries")) DrawPhysicsQuery();
        if (!any) EditorWidgets.EmptyState("No matching sections. Try sky, weather or terrain.");

        bool Section(EditorIcon icon, string label, bool open = false)
        {
            if (!TextFilter.Matches(label, _sceneSearch)) return false;
            any = true;
            return EditorWidgets.SectionCard(icon, label, open || !string.IsNullOrWhiteSpace(_sceneSearch)
                ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        }
    }

    private void DrawProjectInspector()
    {
        if (_windowDraft is null) LoadProjectDraft();
        var (width, height, samples, vsync) = _windowDraft!;
        EditorWidgets.InputText("Project name", ref _projectName, 128);
        EditorWidgets.InputText("Project version", ref _projectVersion, 64);
        if (EditorWidgets.BeginCombo("Startup scene", _projectStartup))
        {
            foreach (var scene in _scenes)
                if (EditorWidgets.SelectionRow(scene, scene == _projectStartup)) _projectStartup = scene;
            ImGui.EndCombo();
        }
        ImGui.TextColored(Muted, "Applied on next launch");
        EditorWidgets.InputInt("Window width", ref width);
        EditorWidgets.InputInt("Window height", ref height);
        if (EditorWidgets.BeginCombo("MSAA samples", samples.ToString()))
        {
            foreach (var count in new[] { 1, 2, 4, 8 })
                if (EditorWidgets.SelectionRow(count.ToString(), count == samples)) samples = count;
            ImGui.EndCombo();
        }
        EditorWidgets.CheckProperty("VSync", ref vsync);
        var (mode, cap) = (_windowDraft.Mode, _windowDraft.FrameRateCap);
        var minimum = (Width: _windowDraft.MinimumWidth, Height: _windowDraft.MinimumHeight);
        EnumCombo("Window mode", ref mode);
        ImGui.SetItemTooltip("How the desktop player starts, until the player's own choice is saved through App.Window.");
        EditorWidgets.InputInt("Frame-rate cap", ref cap);
        ImGui.SetItemTooltip("Frames per second. 0 means no limit.");
        EditorWidgets.InputInt("Minimum width", ref minimum.Width);
        EditorWidgets.InputInt("Minimum height", ref minimum.Height);
        _windowDraft = new ProjectWindow(width, height, samples, vsync)
            { Mode = mode, FrameRateCap = cap, MinimumWidth = minimum.Width, MinimumHeight = minimum.Height };
        if (EditorWidgets.SectionCard(EditorIcon.Settings, "Input bindings"))
        {
            var maps = _assetFiles.Where(ProjectAssets.IsInputMap);
            EditorWidgets.AssetPicker("Input actions", "None", ref _projectInputMap, maps, ref _inputMapSearch,
                key => DisplayName(Path.GetFileName(key)), AssetIcon, _ => null);
            ImGui.TextWrapped("App.Input starts with this asset. Create one in Assets and select it to edit its actions.");
            ImGui.TextWrapped("Named keys for App.InputBindings, one per line, for example Jump=Space.");
            EditorWidgets.InputTextMultiline("##actionBindings", ref _projectInput, 8192, new(-1, 84 * Scale));
        }
        DrawPlayerOptions();
        DrawQuality();
        DrawLocalizationSettings();
        if (EditorWidgets.Action("Save project settings")) Try(() =>
        {
            _optionsDraft.Validate();
            _qualityDraft.Validate();
            _localizationDraft.Validate();
            _projectHeader = _project.UpdateProject(_projectName.Trim(), _projectVersion.Trim(), _projectStartup, _windowDraft, ParseBindings(_projectInput));
            _projectHeader = _project.SetInputMap(_projectInputMap);
            // The options name one of the tiers.
            _projectHeader = _project.UpdateQuality(_ => _qualityDraft);
            _projectHeader = _project.UpdateOptions(_ => _optionsDraft);
            _projectHeader = _project.UpdateLocalization(_ => _localizationDraft);
            Report("Saved project settings");
        });
        ImGui.SameLine();
        if (EditorWidgets.Action("Reload settings")) Try(() => { LoadProjectDraft(); _layerDraft = null; _projectLayers = null; _projectMixer = null; });
        DrawProjectLayers();
        EditorWidgets.Section(EditorIcon.GitBranch, EditorDock.SourceControl);
        if (EditorWidgets.CheckProperty("Show source control panel", ref _sourceControlOpen)) SaveEditorSettings();
    }

    private void LoadProjectDraft()
    {
        var settings = _project.Settings;
        _windowDraft = settings.Window ?? new();
        _optionsDraft = settings.Options ?? new();
        _qualityDraft = settings.Quality ?? new();
        _localizationDraft = settings.Localization ?? new();
        _projectName = settings.Name;
        _projectVersion = settings.ReleaseVersion;
        _projectStartup = settings.StartupScene;
        _projectInputMap = settings.InputMap;
        _projectInput = string.Join('\n', (settings.Input ?? []).Select(binding => $"{binding.Key}={binding.Value}"));
    }

    private static Dictionary<string, Key> ParseBindings(string text)
    {
        var bindings = new Dictionary<string, Key>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !Enum.TryParse<Key>(pair[1], ignoreCase: true, out var key) || !bindings.TryAdd(pair[0], key))
                throw new ArgumentException($"Invalid or duplicate binding '{line}'. Use Action=Key.");
        }
        return bindings;
    }

    private void DrawEnvironment()
    {
        void EditVector(string label, Vector3 value, Func<Lighting, Vector3, Lighting> set, bool color)
        {
            var changed = color ? EditorWidgets.ColorEdit3(label, ref value, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR)
                : EditorWidgets.DragFloat3(label, ref value, 0.02f, -1000, 1000);
            DragEdit(label, changed, () =>
                ScenePresentationEditing.SetEnvironment(_editScene, set(_editScene.Lighting, value)));
        }

        void EditNumber(string label, float value, Func<Lighting, float, Lighting> set, float min, float max, float speed)
        {
            var changed = EditorWidgets.DragFloat(label, ref value, speed, min, max);
            DragEdit(label, changed, () =>
                ScenePresentationEditing.SetEnvironment(_editScene, set(_editScene.Lighting, value)));
        }

        var light = _editScene.Lighting;
        EditVector("Sky zenith color", light.SkyZenith, (l, value) => l with { SkyZenith = value }, true);
        EditVector("Horizon color", light.SkyHorizon, (l, value) => l with { SkyHorizon = value }, true);
        EditVector("Ground color", light.GroundColor, (l, value) => l with { GroundColor = value }, true);
        EditNumber("Shadow distance (m)", light.ShadowDistance, (l, value) => l with { ShadowDistance = value }, 0.001f, 100000, 0.25f);
        EditNumber("Cloud coverage", light.CloudCoverage, (l, value) => l with { CloudCoverage = value }, 0, 1, 0.005f);
        EditNumber("Cloud density", light.CloudDensity, (l, value) => l with { CloudDensity = value }, 0, 100, 0.025f);
        EditNumber("Cloud altitude (m)", light.CloudAltitude, (l, value) => l with { CloudAltitude = value }, 0, 100000, 1);
        EditNumber("Cloud thickness (m)", light.CloudThickness, (l, value) => l with { CloudThickness = value }, 0.001f, 100000, 1);
        EditNumber("Cloud shadow strength", light.CloudShadowStrength, (l, value) => l with { CloudShadowStrength = value }, 0, 1, 0.005f);
        ImGui.SetItemTooltip("How dark the clouds overhead make the ground, water and fog below them. 0 draws no cloud shadows.");
        EditNumber("Cloud shadow blur (m)", light.CloudShadowSoftness, (l, value) => l with { CloudShadowSoftness = value }, 0, 1000, 0.25f);
        var cumulus = light.CumulusClouds;
        if (EditorWidgets.CheckProperty("Cumulus clouds", ref cumulus))
            Try(() => MutateSettings("Cloud shape", () => ScenePresentationEditing.SetEnvironment(
                _editScene, _editScene.Lighting with { CumulusClouds = cumulus })));

        var clock = _editScene.Rendering.TimeOfDay;
        var physical = clock is not null;
        if (EditorWidgets.CheckProperty("Physical sky (time of day)", ref physical))
            Try(() => MutateSettings("Change physical sky", () => _editScene.Rendering.TimeOfDay = physical ? new TimeOfDay() : null));
        if (clock is null) return;
        var hour = (float)clock.Hour;
        DragEdit("Solar hour", EditorWidgets.DragFloat("Solar hour", ref hour, 0.02f, 0, 23.99f), () => Clock().Hour = hour);
        var day = clock.Date.DayOfYear;
        DragEdit("Day of year", EditorWidgets.DragInt("Day of year", ref day, 1, 1, 365),
            () => Clock().Date = new DateOnly(Clock().Date.Year, 1, 1).AddDays(day - 1));
        var latitude = (float)clock.Latitude;
        DragEdit("Latitude", EditorWidgets.DragFloat("Latitude (°)", ref latitude, 0.1f, -90, 90), () => Clock().Latitude = latitude);
        var speed = (float)clock.Speed;
        DragEdit("Clock speed", EditorWidgets.DragFloat("Hours per second in Play", ref speed, 0.005f, -24, 24), () => Clock().Speed = speed);

        TimeOfDay Clock() => _editScene.Rendering.TimeOfDay!;
    }

    private void DrawPresentation()
    {
        var rendering = _editScene.Rendering;
        var skybox = rendering.SkyboxKey;
        if (AssetCombo("HDR skybox", "Procedural sky", ref skybox, hdr: true))
            Try(() => MutateSettings("Change skybox", () =>
            {
                if (skybox is not null) _assets.ValidateSkybox(skybox);
                _editScene.Rendering.SkyboxKey = skybox;
                _graphics.BindSkybox(_editScene);
            }));
        var post = rendering.PostProcessing;
        var toneMapping = post.ToneMapping;
        if (EnumCombo("Tone mapping", ref toneMapping)) Try(() => MutateSettings("Change tone mapping", () => Apply(r => r.PostProcessing.ToneMapping = toneMapping)));
        ImGui.SetItemTooltip("ACES rolls off bright light. Neutral shows colours up to 1 as authored.");
        Toggle("FXAA", post.Fxaa, (r, value) => r.PostProcessing.Fxaa = value);
        Number("Exposure", rendering.Exposure, (r, value) => r.Exposure = value, 0.001f, 4);
        Toggle("Automatic exposure", post.AutoExposure, (r, value) => r.PostProcessing.AutoExposure = value);
        if (post.AutoExposure)
        {
            var metering = post.Metering;
            if (EnumCombo("Metering", ref metering)) Try(() => MutateSettings("Change metering", () => Apply(r => r.PostProcessing.Metering = metering)));
            Number("Exposure compensation (stops)", post.ExposureCompensation, (r, value) => r.PostProcessing.ExposureCompensation = value, -16, 16);
            Number("Min EV", post.MinEv, (r, value) => r.PostProcessing.MinEv = value, -16, post.MaxEv, 0.02f);
            Number("Max EV", post.MaxEv, (r, value) => r.PostProcessing.MaxEv = value, post.MinEv, 16, 0.02f);
            Number("Adaptation speed up (1/s)", post.AdaptationSpeedUp, (r, value) => r.PostProcessing.AdaptationSpeedUp = value, 0, 100);
            Number("Adaptation speed down (1/s)", post.AdaptationSpeedDown, (r, value) => r.PostProcessing.AdaptationSpeedDown = value, 0, 100);
        }
        Number("Bloom", rendering.BloomStrength, (r, value) => r.BloomStrength = value, 0, 2);
        Number("God rays", rendering.GodRayStrength, (r, value) => r.GodRayStrength = value, 0, 4);
        Number("Lens flare", rendering.LensFlareStrength, (r, value) => r.LensFlareStrength = value, 0, 4);
        Number("Contrast", post.Contrast, (r, value) => r.PostProcessing.Contrast = value, 0, 2);
        Number("Saturation", post.Saturation, (r, value) => r.PostProcessing.Saturation = value, 0, 2);
        Number("Temperature", post.Temperature, (r, value) => r.PostProcessing.Temperature = value, -1, 1);
        Number("Tint", post.Tint, (r, value) => r.PostProcessing.Tint = value, -1, 1);
        Channels("Lift", post.Lift, (r, value) => r.PostProcessing.Lift = value, -1, 1);
        Channels("Gamma", post.Gamma, (r, value) => r.PostProcessing.Gamma = value, 0.1f, 5);
        Channels("Gain", post.Gain, (r, value) => r.PostProcessing.Gain = value, 0, 4);
        var lut = post.Lut;
        if (AssetCombo("Color table", "None", ref lut, hdr: false))
            Try(() => MutateSettings("Change color table", () =>
            {
                if (lut is not null) _assets.ValidateColorTable(lut);
                Apply(r => r.PostProcessing.Lut = lut);
            }));
        if (post.Lut is not null) Number("Color table strength", post.LutStrength, (r, value) => r.PostProcessing.LutStrength = value, 0, 1);
        Number("Vignette", post.Vignette, (r, value) => r.PostProcessing.Vignette = value, 0, 1);
        Number("Film grain", post.FilmGrain, (r, value) => r.PostProcessing.FilmGrain = value, 0, 1);
        EditorWidgets.Section(EditorIcon.Settings, "Point, spot and area shadows");
        var pointBudget = rendering.PointShadowBudget;
        DragEdit("Point shadow budget", EditorWidgets.DragInt("Point shadow budget", ref pointBudget, 1, 0, Renderer.MaxShadowedPointLights, flags: ImGuiSliderFlags.AlwaysClamp),
            () => Apply(r => r.PointShadowBudget = pointBudget));
        Number("Point shadow distance (m)", rendering.PointShadowDistance, (r, value) => r.PointShadowDistance = value, 0, 1000);
        var spotBudget = rendering.SpotShadowBudget;
        DragEdit("Spot shadow budget", EditorWidgets.DragInt("Spot and area shadow budget", ref spotBudget, 1, 0, Renderer.MaxShadowedSpotLights, flags: ImGuiSliderFlags.AlwaysClamp),
            () => Apply(r => r.SpotShadowBudget = spotBudget));
        Number("Spot and area shadow distance (m)", rendering.SpotShadowDistance, (r, value) => r.SpotShadowDistance = value, 0, 1000);
        if (EditorWidgets.BeginCombo("Soft shadow quality", rendering.SoftShadowQuality.ToString()))
        {
            foreach (var quality in Enum.GetValues<SoftShadowQuality>())
                if (EditorWidgets.SelectionRow(quality.ToString(), quality == rendering.SoftShadowQuality))
                    Try(() => MutateSettings("Change soft shadow quality", () => Apply(r => r.SoftShadowQuality = quality)));
            ImGui.EndCombo();
        }
        EditorWidgets.Section(EditorIcon.Settings, "Levels of detail");
        Number("Level of detail bias", rendering.LodBias, (r, value) => r.LodBias = value, 0, 16);
        ImGui.SetItemTooltip("How large meshes count when their level is chosen: 2 keeps each level up to twice the distance. Multiplies the quality tier's and each mesh's own.");
        var shadowLods = rendering.ShadowLodOffset;
        DragEdit("Simpler shadow levels", EditorWidgets.DragInt("Simpler shadow levels", ref shadowLods, 0.05f, 0, MeshLodSettings.MaxLevels),
            () => Apply(r => r.ShadowLodOffset = shadowLods));
        ImGui.SetItemTooltip("How many levels simpler than the mesh its shadow is drawn. More saves time, and a mesh may then put small dark patches on itself.");
        EditorWidgets.Section(EditorIcon.Settings, "Textures");
        Number("Wait for textures (s)", rendering.TextureWaitSeconds, (r, value) => r.TextureWaitSeconds = value, 0, 60);
        ImGui.SetItemTooltip("The most seconds the loading screen stays until the textures in view are sharp. 0 starts the scene at once.");
        EditorWidgets.Section(EditorIcon.Settings, "Outlines");
        var outlines = rendering.Outlines;
        Toggle("Inverted hull", outlines.InvertedHull, (r, value) => r.Outlines.InvertedHull = value);
        Toggle("Screen-space outlines", outlines.ScreenSpace, (r, value) => r.Outlines.ScreenSpace = value);
        var width = outlines.Thickness;
        DragEdit("Outline thickness", EditorWidgets.DragInt("Outline thickness (px)", ref width, 1, 0, 12),
            () => Apply(r => r.Outlines.Thickness = width));
        var ink = outlines.Color;
        DragEdit("Outline color", EditorWidgets.ColorEdit4("Outline color (linear)", ref ink), () => Apply(r => r.Outlines.Color = ink));
        Number("Outline depth threshold", outlines.DepthThreshold, (r, value) => r.Outlines.DepthThreshold = value, 0.001f, 1);
        Number("Outline normal threshold", outlines.NormalThreshold, (r, value) => r.Outlines.NormalThreshold = value, 0.01f, 2);
        EditorWidgets.Section(EditorIcon.Settings, "Lens");
        Toggle("Depth of field", post.DepthOfField, (r, value) => r.PostProcessing.DepthOfField = value);
        if (post.DepthOfField)
        {
            Toggle("Centre autofocus", post.Autofocus, (r, value) => r.PostProcessing.Autofocus = value);
            Number("Focus distance (m)", post.FocusDistance, (r, value) => r.PostProcessing.FocusDistance = value, 0.1f, 100000);
            Number("Aperture (f-stop)", post.Aperture, (r, value) => r.PostProcessing.Aperture = value, 0.7f, 64);
            Number("Focal length (mm)", post.FocalLength, (r, value) => r.PostProcessing.FocalLength = value, 1, 300);
        }
        Toggle("Motion blur", post.MotionBlur, (r, value) => r.PostProcessing.MotionBlur = value);
        if (post.MotionBlur)
        {
            Number("Shutter angle (°)", post.ShutterAngle, (r, value) => r.PostProcessing.ShutterAngle = value, 0, 360);
            Number("Motion blur radius (px)", post.MotionBlurMaxRadius,
                (r, value) => r.PostProcessing.MotionBlurMaxRadius = value, 0, PostProcessMath.MaxMotionRadius);
        }

        EditorWidgets.Section(EditorIcon.PanelsTopLeft, "Game UI");
        var lightTheme = _editScene.LightUiTheme;
        if (EditorWidgets.CheckProperty("Light theme", ref lightTheme))
            Try(() => MutateSettings("Change game UI theme", () => _editScene.LightUiTheme = lightTheme));
        Number("Backdrop blur (px)", post.BackgroundBlurRadius, (r, value) => r.PostProcessing.BackgroundBlurRadius = value, 0, 96);

        EditorWidgets.Section(EditorIcon.Settings, "Volumetric fog");
        var fog = rendering.Fog;
        Toggle("Fog enabled", fog.Enabled, (r, value) => r.Fog.Enabled = value);
        Number("Fog density", fog.Density, (r, value) => r.Fog.Density = value, 0, 1, 0.001f);
        Number("Fog height falloff", fog.HeightFalloff, (r, value) => r.Fog.HeightFalloff = value, 0, 10);
        Number("Fog base height (m)", fog.BaseHeight, (r, value) => r.Fog.BaseHeight = value, -100000, 100000, 0.1f);
        Number("Fog anisotropy", fog.Anisotropy, (r, value) => r.Fog.Anisotropy = value, -0.95f, 0.95f);
        Number("Fog noise strength", fog.NoiseStrength, (r, value) => r.Fog.NoiseStrength = value, 0, 1);
        var albedo = fog.Albedo;
        DragEdit("Fog albedo", EditorWidgets.ColorEdit3("Fog albedo (linear)", ref albedo), () => Apply(r => r.Fog.Albedo = albedo));
        Toggle("Fog follows the global wind", fog.FollowWind, (r, value) => r.Fog.FollowWind = value);
        var fogWind = fog.Wind;
        if (!fog.FollowWind) DragEdit("Fog wind", EditorWidgets.DragFloat3("Fog wind (m/s)", ref fogWind, 0.05f), () => Apply(r => r.Fog.Wind = fogWind));

        var fogChannels = fog.LightChannels;
        if (EditorWidgets.MaskCombo("Fog light channels", ref fogChannels, PhysicsLayers.Count, Layers.NameOf))
            Try(() => MutateSettings("Change fog light channels", () => _editScene.Rendering.Fog.LightChannels = fogChannels));
        ImGui.SetItemTooltip("The lights with one of these layers in their channels shine into the fog.");

        if (EditorWidgets.BeginCombo("Fog light beams", fog.BeamQuality.ToString()))
        {
            foreach (var quality in Enum.GetValues<FogBeamQuality>())
                if (EditorWidgets.SelectionRow(quality.ToString(), quality == fog.BeamQuality))
                    Try(() => MutateSettings("Change fog light beams", () => Apply(r => r.Fog.BeamQuality = quality)));
            ImGui.EndCombo();
        }
        ImGui.SetItemTooltip("How finely point and spot lights that cast shadows also cast them in the fog. Off lets them shine through walls.");

        DrawFogVolumes(fog);

        EditorWidgets.Section(EditorIcon.Settings, "Screen-space lighting");
        var screen = rendering.ScreenSpace;
        Toggle("GTAO", screen.AmbientOcclusion, (r, value) => r.ScreenSpace.AmbientOcclusion = value);
        Number("AO radius (m)", screen.OcclusionRadius, (r, value) => r.ScreenSpace.OcclusionRadius = value, 0.05f, 20);
        Number("AO strength", screen.OcclusionStrength, (r, value) => r.ScreenSpace.OcclusionStrength = value, 0, 1);
        Toggle("SSR", screen.Reflections, (r, value) => r.ScreenSpace.Reflections = value);
        Number("SSR distance (m)", screen.ReflectionDistance, (r, value) => r.ScreenSpace.ReflectionDistance = value, 1, 100);
        Number("SSR thickness (m)", screen.ReflectionThickness, (r, value) => r.ScreenSpace.ReflectionThickness = value, 0.01f, 2);

        EditorWidgets.Section(EditorIcon.Settings, "Subsurface and world text");
        Number("Scattering radius", rendering.SubsurfaceRadius, (r, value) => r.SubsurfaceRadius = value, 0, 1, 0.001f);
        Number("Scattering strength", rendering.SubsurfaceStrength, (r, value) => r.SubsurfaceStrength = value, 0, 1);
        Number("World text fog density", rendering.WorldTextFogDensity, (r, value) => r.WorldTextFogDensity = value, 0, 1, 0.001f);

        void Toggle(string label, bool value, Action<SceneRendering, bool> set)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) Try(() => MutateSettings($"Toggle {label}", () => Apply(r => set(r, value))));
        }

        void Channels(string label, Vector3 value, Action<SceneRendering, Vector3> set, float min, float max) =>
            DragEdit(label, EditorWidgets.DragFloat3($"{label} (RGB)", ref value, 0.005f, min, max), () => Apply(r => set(r, value)));

        void Number(string label, float value, Action<SceneRendering, float> set, float min, float max, float speed = 0.01f) =>
            DragEdit(label, EditorWidgets.DragFloat(label, ref value, speed, min, max), () => Apply(r => set(r, value)));

        void Apply(Action<SceneRendering> change)
        {
            change(_editScene.Rendering);
            ScenePresentationEditing.ValidateRendering(_editScene.Rendering);
        }
    }

    private void DrawFogVolumes(VolumetricFogSettings fog)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Lightbulb, $"Local fog volumes ({fog.Volumes.Length})")) return;
        var volumes = fog.Volumes.ToArray();
        for (var i = 0; i < volumes.Length; i++)
        {
            var index = i;
            var volume = volumes[i];
            var center = volume.Center;
            var extent = volume.HalfExtents;
            var amount = volume.Amount;
            var clear = volume.Blend == FogVolumeBlend.Clear;
            ImGui.PushID(i);
            if (EditorWidgets.CheckProperty("Clears fog", ref clear))
                Try(() => MutateSettings("Change fog volume blend",
                    () => Replace(volume.With(clear ? FogVolumeBlend.Clear : FogVolumeBlend.Add))));
            DragEdit($"Fog volume {i} centre", EditorWidgets.DragFloat3("Center", ref center, 0.1f),
                () => Replace(volume.With(center, extent, amount)));
            var resized = volume.IsSphere ? EditorWidgets.DragFloat("Radius", ref extent.X, 0.1f, 0.01f, 100000)
                : EditorWidgets.DragFloat3("Half extents", ref extent, 0.1f, 0.01f, 100000);
            DragEdit($"Fog volume {i} extent", resized, () => Replace(volume.With(center, extent, amount)));
            var changed = clear ? EditorWidgets.DragFloat("Clearing", ref amount, 0.01f, 0, 1)
                : EditorWidgets.DragFloat("Density", ref amount, 0.01f, 0, 100);
            DragEdit($"Fog volume {i} amount", changed, () => Replace(volume.With(center, extent, amount)));
            if (EditorWidgets.Action("Remove volume", EditorTone.Danger))
                Try(() => MutateSettings("Remove fog volume", () => fog.SetVolumes([.. volumes[..index], .. volumes[(index + 1)..]])));
            ImGui.PopID();

            void Replace(FogVolume replacement)
            {
                var updated = fog.Volumes.ToArray();
                updated[index] = replacement;
                fog.SetVolumes(updated);
            }
        }
        if (volumes.Length < VolumetricFogSettings.MaxVolumes)
        {
            if (EditorWidgets.Action("Add box"))
                Try(() => MutateSettings("Add box fog volume", () => fog.SetVolumes([.. volumes, FogVolume.Box(Vector3.Zero, Vector3.One, 0.1f)])));
            ImGui.SameLine();
            if (EditorWidgets.Action("Add sphere"))
                Try(() => MutateSettings("Add spherical fog volume", () => fog.SetVolumes([.. volumes, FogVolume.Sphere(Vector3.Zero, 1, 0.1f)])));
            ImGui.SameLine();
            if (EditorWidgets.Action("Add clearing box"))
                Try(() => MutateSettings("Add clearing fog volume", () => fog.SetVolumes([.. volumes, FogVolume.ClearBox(Vector3.Zero, Vector3.One, 0.9f)])));
        }
        ImGui.TreePop();
    }

    private void DrawRayPresentation()
    {
        if (!Renderer.SupportsRayQuery) ImGui.TextDisabled("Hardware ray query unavailable");
        else if (!Renderer.SupportsRayMaterials) ImGui.TextDisabled("Ray-traced reflections and DDGI unavailable");
        var ray = _editScene.Rendering.RayTracing;
        var grid = ray.Probes ?? new ProbeGrid(new(-3, 0.5f, -3), 1f, 7, 4, 7);
        Toggle("Acceleration structures", ray.BuildGeometry, value => Current().BuildGeometry = value);
        Toggle("Ray-traced shadows", ray.Shadows, value => Current().Shadows = value);
        Toggle("Ray-traced reflections", ray.Reflections, value => Current().Reflections = value);
        Toggle("DDGI", ray.DiffuseGlobalIllumination, value =>
        {
            Current().DiffuseGlobalIllumination = value;
            if (value) Current().Probes ??= grid;
        });
        var mask = (uint)ray.Mask;
        if (EditorWidgets.MaskCombo("Ray visibility mask", ref mask, 8, EditorWidgets.RayGroup))
            Try(() => MutateSettings("Change ray visibility mask", () => Current().Mask = (byte)mask));
        if (ray.Shadows)
        {
            Number("Sun radius (°)", float.RadiansToDegrees(ray.SunRadius), value => Current().SunRadius = float.DegreesToRadians(value),
                0, float.RadiansToDegrees(0.25f), 0.05f);
            Number("Local light radius (m)", ray.LocalLightRadius, value => Current().LocalLightRadius = value, 0, 10);
        }
        if (ray.Reflections)
        {
            Number("Reflection roughness cutoff", ray.ReflectionRoughness, value => Current().ReflectionRoughness = value, 0, 1);
            Number("Reflection distance (m)", ray.ReflectionDistance, value => Current().ReflectionDistance = value, 0.1f, 100000, 0.1f);
        }
        if (ray.DiffuseGlobalIllumination)
        {
            Toggle("Show probes", ray.DebugProbes, value => Current().DebugProbes = value);
            var (origin, spacing, x, y, z) = (grid.Origin, grid.Spacing, grid.X, grid.Y, grid.Z);
            DragEdit("Probe origin", EditorWidgets.DragFloat3("Probe origin", ref origin, 0.05f), SaveGrid);
            DragEdit("Probe spacing", EditorWidgets.DragFloat("Probe spacing (m)", ref spacing, 0.05f, 0.05f, 1000), SaveGrid);
            DragEdit("Probes X", EditorWidgets.DragInt("Probes X", ref x, 0.1f, 2, ProbeGrid.MaxAxis), SaveGrid);
            DragEdit("Probes Y", EditorWidgets.DragInt("Probes Y", ref y, 0.1f, 2, ProbeGrid.MaxAxis), SaveGrid);
            DragEdit("Probes Z", EditorWidgets.DragInt("Probes Z", ref z, 0.1f, 2, ProbeGrid.MaxAxis), SaveGrid);
            Number("Probe hysteresis", ray.ProbeHysteresis, value => Current().ProbeHysteresis = value, 0, 0.99f, 0.005f);

            void SaveGrid() => Current().Probes = new ProbeGrid(origin, spacing, x, y, z);
        }

        RayTracingSettings Current() => _editScene.Rendering.RayTracing;

        void Toggle(string label, bool value, Action<bool> set)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) Try(() => MutateSettings($"Toggle {label}", () => set(value)));
        }

        void Number(string label, float value, Action<float> set, float min, float max, float speed = 0.01f) =>
            DragEdit(label, EditorWidgets.DragFloat(label, ref value, speed, min, max), () => set(value));
    }

    private bool AssetCombo(string label, string empty, ref string? value, bool hdr) =>
        PickAsset(label, empty, ref value, _images.Where(image => ProjectAssets.IsSkybox(image) == hdr));
}
