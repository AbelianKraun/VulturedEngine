using System.Numerics;
using ImGuiNET;
using Silk.NET.Input;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly string[] CubeFaceLabels = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"];
    private LightKind _lightKind;
    private int? _lightIndex;
    private LightSettings? _lightDraft;
    private string? _lightDraftRevision;
    private ProjectWindow? _windowDraft;
    private string _projectName = "";
    private string _projectVersion = "";
    private string _projectStartup = "";
    private string _projectInput = "";

    private void DrawSceneInspector()
    {
        if (EditorWidgets.SectionCard(EditorIcon.Camera, "Main camera", ImGuiTreeNodeFlags.DefaultOpen)) DrawLens();
        if (EditorWidgets.SectionCard(EditorIcon.Lightbulb, "Sun, sky and clouds")) DrawEnvironment();
        if (EditorWidgets.SectionCard(EditorIcon.Image, "Image and post-processing")) DrawPresentation();
        if (EditorWidgets.SectionCard(EditorIcon.Sparkles, "Ray tracing")) DrawRayPresentation();
        if (_inspectLight) ImGui.SetNextItemOpen(true);
        if (EditorWidgets.SectionCard(EditorIcon.Lightbulb, "Local lights", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (_inspectLight) ImGui.SetScrollHereY(0);
            _inspectLight = false;
            DrawLights();
        }
        if (EditorWidgets.SectionCard(EditorIcon.Zap, "Weather and electricity")) DrawWeatherInspector();
        if (EditorWidgets.SectionCard(EditorIcon.Mountain, "Terrain")) DrawTerrainInspector();
        if (EditorWidgets.SectionCard(EditorIcon.Waves, "Ocean")) DrawOceanInspector();
        if (EditorWidgets.SectionCard(EditorIcon.Sticker, "Decals"))
        {
            var enabled = _editScene.DecalsEnabled;
            if (EditorWidgets.CheckProperty("Enable decals", ref enabled))
                Try(() => MutateSettings("Enable decals", () => _editScene.DecalsEnabled = enabled));
            var budget = _editScene.Decals.Budget;
            DragEdit("dynamic decal budget", EditorWidgets.DragInt("Dynamic decal budget", ref budget, 1, 0, DecalPool.MaxBudget),
                () => _editScene.Decals.Budget = Math.Clamp(budget, 0, DecalPool.MaxBudget));
        }
        if (EditorWidgets.SectionCard(EditorIcon.MirrorRectangular, "Planar reflections"))
        {
            var budget = _editScene.MirrorBudget;
            DragEdit("mirror budget", EditorWidgets.DragInt("Mirrors per frame", ref budget, 1, 0, int.MaxValue),
                () => _editScene.MirrorBudget = Math.Max(0, budget));
        }
        if (EditorWidgets.SectionCard(EditorIcon.Atom, "PhysX queries")) DrawPhysicsQuery();
    }

    private void DrawOceanInspector()
    {
        var settings = _editScene.Ocean;
        var enabled = settings is not null;
        if (EditorWidgets.CheckProperty("Enable ocean", ref enabled))
        {
            Try(() => MutateSettings(enabled ? "Enable ocean" : "Disable ocean", () => _editScene.Ocean = enabled ? new OceanSettings() : null));
            return;
        }
        if (settings is null) return;

        var elevation = settings.Elevation;
        DragEdit("ocean elevation", EditorWidgets.DragFloat("Elevation (m)", ref elevation, 0.1f),
            () => _editScene.Ocean = settings with { Elevation = elevation });
        WaterInspector.DrawSettings(_editScene.Ocean ?? settings, (field, changed, edited) =>
        {
            if (field == "ocean preset") Try(() => MutateSettings("Change ocean preset", () => _editScene.Ocean = edited));
            else DragEdit(field, changed, () => _editScene.Ocean = edited);
        });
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
        _windowDraft = new ProjectWindow(width, height, samples, vsync);
        if (EditorWidgets.SectionCard(EditorIcon.Settings, "Input bindings"))
        {
            ImGui.TextWrapped("One action per line, for example Jump=Space.");
            EditorWidgets.InputTextMultiline("##actionBindings", ref _projectInput, 8192, new(-1, 84 * Scale));
        }
        if (EditorWidgets.Action("Save project settings")) Try(() =>
        {
            _project.UpdateProject(_projectName.Trim(), _projectVersion.Trim(), _projectStartup, _windowDraft, ParseBindings(_projectInput));
            Report("Saved project settings");
        });
        ImGui.SameLine();
        if (EditorWidgets.Action("Reload settings")) Try(() => { LoadProjectDraft(); _layerDraft = null; _projectLayers = null; });
        DrawProjectLayers();
        EditorWidgets.Section(EditorIcon.GitBranch, EditorDock.SourceControl);
        if (EditorWidgets.CheckProperty("Show source control panel", ref _sourceControlOpen)) SaveEditorSettings();
    }

    private void LoadProjectDraft()
    {
        var settings = _project.Settings;
        _windowDraft = settings.Window ?? new();
        _projectName = settings.Name;
        _projectVersion = settings.ReleaseVersion;
        _projectStartup = settings.StartupScene;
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

    private void DrawLens()
    {
        if (EditorWidgets.Action("Use current view")) Try(() => MutateSettings("Set camera to current view", () =>
            SceneEditing.SetCamera(_editScene, _viewCamera.Position, _viewCamera.Position + _viewCamera.Forward)));
        ImGui.SameLine();
        if (EditorWidgets.Action("Go to camera")) ResetView();
        var camera = _editScene.Camera;
        if (EditorWidgets.BeginCombo("Projection", camera.Projection.ToString()))
        {
            foreach (var mode in Enum.GetValues<ProjectionMode>())
                if (EditorWidgets.SelectionRow(mode.ToString(), mode == camera.Projection))
                    Try(() => MutateSettings("Change camera projection", () => ScenePresentationEditing.SetLens(camera, mode, camera.FieldOfView / ScenePresentationEditing.ToRadians,
                        camera.OrthographicSize, camera.Near, camera.Far)));
            ImGui.EndCombo();
        }
        var fov = camera.FieldOfView / ScenePresentationEditing.ToRadians;
        var size = camera.OrthographicSize;
        var near = camera.Near;
        var far = camera.Far;
        if (camera.Projection == ProjectionMode.Perspective)
            DragEdit("fov", EditorWidgets.DragFloat("Field of view", ref fov, 0.25f, 1, 175), Apply);
        else
            DragEdit("ortho", EditorWidgets.DragFloat("Half-height", ref size, 0.05f, 0.01f, 100000), Apply);
        DragEdit("near", EditorWidgets.DragFloat("Near clip", ref near, 0.01f, 0.0001f, MathF.Max(0.0001f, far - 0.001f)), Apply);
        DragEdit("far", EditorWidgets.DragFloat("Far clip", ref far, 0.5f, near + 0.001f, 1000000), Apply);

        void Apply() => ScenePresentationEditing.SetLens(camera, camera.Projection, fov, size, near, far);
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
        EditVector("Sun direction", light.SunDirection, (l, value) => l with { SunDirection = value }, false);
        EditVector("Sun color", light.SunColor, (l, value) => l with { SunColor = value }, true);
        EditVector("Sky zenith color", light.SkyZenith, (l, value) => l with { SkyZenith = value }, true);
        EditVector("Horizon color", light.SkyHorizon, (l, value) => l with { SkyHorizon = value }, true);
        EditVector("Ground color", light.GroundColor, (l, value) => l with { GroundColor = value }, true);
        EditNumber("Shadow distance (m)", light.ShadowDistance, (l, value) => l with { ShadowDistance = value }, 0.001f, 100000, 0.25f);
        EditNumber("Cloud coverage", light.CloudCoverage, (l, value) => l with { CloudCoverage = value }, 0, 1, 0.005f);
        EditNumber("Cloud density", light.CloudDensity, (l, value) => l with { CloudDensity = value }, 0, 10, 0.025f);
        EditNumber("Cloud altitude (m)", light.CloudAltitude, (l, value) => l with { CloudAltitude = value }, 0, 100000, 1);
        EditNumber("Cloud thickness (m)", light.CloudThickness, (l, value) => l with { CloudThickness = value }, 0.001f, 100000, 1);
        var wind = light.WindVelocity;
        DragEdit("Cloud wind", EditorWidgets.DragFloat2("Cloud wind XZ (m/s)", ref wind, 0.1f), () =>
            ScenePresentationEditing.SetEnvironment(_editScene, _editScene.Lighting with { WindVelocity = wind }));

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
        Toggle("FXAA", post.Fxaa, (r, value) => r.PostProcessing.Fxaa = value);
        Number("Exposure", rendering.Exposure, (r, value) => r.Exposure = value, 0.001f, 4);
        Number("Bloom", rendering.BloomStrength, (r, value) => r.BloomStrength = value, 0, 2);
        Number("God rays", rendering.GodRayStrength, (r, value) => r.GodRayStrength = value, 0, 4);
        Number("Lens flare", rendering.LensFlareStrength, (r, value) => r.LensFlareStrength = value, 0, 4);
        Number("Contrast", post.Contrast, (r, value) => r.PostProcessing.Contrast = value, 0, 2);
        Number("Saturation", post.Saturation, (r, value) => r.PostProcessing.Saturation = value, 0, 2);
        Number("Temperature", post.Temperature, (r, value) => r.PostProcessing.Temperature = value, -1, 1);
        Number("Vignette", post.Vignette, (r, value) => r.PostProcessing.Vignette = value, 0, 1);
        Number("Film grain", post.FilmGrain, (r, value) => r.PostProcessing.FilmGrain = value, 0, 1);
        EditorWidgets.Section(EditorIcon.Settings, "Point shadows");
        var pointBudget = rendering.PointShadowBudget;
        DragEdit("Point shadow budget", EditorWidgets.DragInt("Point shadow budget", ref pointBudget, 1, 0, Renderer.MaxShadowedPointLights),
            () => _editScene.Rendering.PointShadowBudget = pointBudget);
        Number("Point shadow distance (m)", rendering.PointShadowDistance, (r, value) => r.PointShadowDistance = value, 0, 1000);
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
        var fogWind = fog.Wind;
        DragEdit("Fog wind", EditorWidgets.DragFloat3("Fog wind (m/s)", ref fogWind, 0.05f), () => Apply(r => r.Fog.Wind = fogWind));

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
            var center = new Vector3(volume.CenterDensity.X, volume.CenterDensity.Y, volume.CenterDensity.Z);
            var extent = new Vector3(volume.ExtentsShape.X, volume.ExtentsShape.Y, volume.ExtentsShape.Z);
            var density = volume.CenterDensity.W;
            var sphere = volume.ExtentsShape.W != 0;
            ImGui.PushID(i);
            DragEdit($"Fog volume {i} centre", EditorWidgets.DragFloat3("Center", ref center, 0.1f),
                () => Replace(center, extent, density));
            var resized = sphere ? EditorWidgets.DragFloat("Radius", ref extent.X, 0.1f, 0.01f, 100000)
                : EditorWidgets.DragFloat3("Half extents", ref extent, 0.1f, 0.01f, 100000);
            DragEdit($"Fog volume {i} extent", resized, () => Replace(center, extent, density));
            DragEdit($"Fog volume {i} density", EditorWidgets.DragFloat("Density", ref density, 0.01f, 0, 100),
                () => Replace(center, extent, density));
            if (EditorWidgets.Action("Remove volume", EditorTone.Danger))
                Try(() => MutateSettings("Remove fog volume", () => fog.SetVolumes([.. volumes[..index], .. volumes[(index + 1)..]])));
            ImGui.PopID();

            void Replace(Vector3 position, Vector3 halfExtents, float amount)
            {
                var updated = fog.Volumes.ToArray();
                updated[index] = sphere ? FogVolume.Sphere(position, halfExtents.X, amount)
                    : FogVolume.Box(position, halfExtents, amount);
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

    private void SelectLight(LightKind kind, int index)
    {
        _lightKind = kind;
        _lightIndex = index;
        _lightDraft = ScenePresentationEditing.ReadLight(_editScene, kind, index);
        _lightDraftRevision = _revision;
    }

    private void DrawLights()
    {
        if (_lightDraftRevision != _revision)
        {
            _lightDraft = null;
            _lightDraftRevision = _revision;
        }
        if (EditorWidgets.BeginCombo("Kind", _lightKind.ToString()))
        {
            foreach (var kind in Enum.GetValues<LightKind>())
                if (EditorWidgets.SelectionRow(kind.ToString(), kind == _lightKind))
                {
                    _lightKind = kind;
                    _lightDraft = null;
                    _lightIndex = null;
                }
            ImGui.EndCombo();
        }
        if (EditorWidgets.BeginCombo("Light", _lightDraft is null ? "Choose a light" : _lightIndex is { } selected ? $"Light {selected + 1}" : "New light"))
        {
            if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Lightbulb, "New light")))
            {
                _lightDraft = ScenePresentationEditing.DefaultLight;
                _lightIndex = null;
            }
            for (var index = 0; index < ScenePresentationEditing.Count(_editScene, _lightKind); index++)
                if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Lightbulb, $"Light {index + 1}"), index == _lightIndex))
                    SelectLight(_lightKind, index);
            ImGui.EndCombo();
        }
        if (_lightDraft is not { } light) return;
        var (position, color, range) = (light.Position, light.Color, light.Range);
        EditorWidgets.DragFloat3("Light position", ref position, 0.05f);
        EditorWidgets.ColorEdit3("Light color", ref color, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR);
        EditorWidgets.DragFloat("Range", ref range, 0.15f, 0.001f, 100000);
        light = light with { Position = position, Color = color, Range = range };
        if (_lightKind == LightKind.Point)
        {
            var casts = light.CastShadows;
            EditorWidgets.CheckProperty("Cast shadows", ref casts);
            light = light with { CastShadows = casts };
            if (casts)
            {
                if (EditorWidgets.BeginCombo("Shadow resolution", light.ShadowResolution.ToString()))
                {
                    if (EditorWidgets.SelectionRow("Low (128)", light.ShadowResolution == PointShadowResolution.Low))
                        light = light with { ShadowResolution = PointShadowResolution.Low };
                    if (EditorWidgets.SelectionRow("Medium (256)", light.ShadowResolution == PointShadowResolution.Medium))
                        light = light with { ShadowResolution = PointShadowResolution.Medium };
                    if (EditorWidgets.SelectionRow("High (512)", light.ShadowResolution == PointShadowResolution.High))
                        light = light with { ShadowResolution = PointShadowResolution.High };
                    ImGui.EndCombo();
                }
                var bias = light.ShadowBias;
                EditorWidgets.DragFloat("Shadow bias", ref bias, 0.05f, 0f, 10f, "%.2f", ImGuiSliderFlags.AlwaysClamp);
                light = light with { ShadowBias = bias };
            }
            if (EditorWidgets.TreeSection(EditorIcon.Lightbulb, "Cubemap cookie"))
            {
                var faces = new string[CubeTexture.FaceCount];
                for (var index = 0; index < faces.Length; index++)
                {
                    string? key = light.CubeFaces is { Length: CubeTexture.FaceCount } previous ? previous[index] : null;
                    AssetCombo(CubeFaceLabels[index], "None", ref key, hdr: false);
                    faces[index] = key ?? "";
                }
                light = light with { CubeFaces = faces.All(string.IsNullOrEmpty) ? null : faces };
                ImGui.TreePop();
            }
        }
        else
        {
            var image = light.Image;
            AssetCombo("Light image", "None", ref image, hdr: false);
            light = light with { Image = image };
            if (_lightKind == LightKind.Spot)
            {
                var (direction, inner, outer) = (light.Direction, light.InnerDegrees, light.OuterDegrees);
                EditorWidgets.DragFloat3("Spot direction", ref direction, 0.02f);
                EditorWidgets.DragFloat("Outer angle", ref outer, 0.1f, 0.1f, 89);
                EditorWidgets.DragFloat("Inner angle", ref inner, 0.1f, 0, outer);
                light = light with { Direction = direction, InnerDegrees = inner, OuterDegrees = outer };
            }
            else
            {
                var (right, up, intensity, twoSided) = (light.Right, light.Up, light.Intensity, light.TwoSided);
                EditorWidgets.DragFloat3("Right half-axis", ref right, 0.02f);
                EditorWidgets.DragFloat3("Up half-axis", ref up, 0.02f);
                EditorWidgets.DragFloat("Intensity", ref intensity, 0.05f, 0, 1000);
                EditorWidgets.CheckProperty("Two-sided", ref twoSided);
                light = light with { Right = right, Up = up, Intensity = intensity, TwoSided = twoSided };
            }
        }
        _lightDraft = light;
        if (EditorWidgets.Action(_lightIndex is null ? "Add light" : "Apply light"))
            Try(() => MutateSettings(_lightIndex is null ? "Add light" : "Edit light", () =>
            {
                var index = ScenePresentationEditing.SaveLight(_editScene, _assets, _lightKind, _lightIndex, light);
                _graphics.Bind(_editScene);
                _lightIndex = index;
                Report("Light applied");
            }));
        ImGui.SameLine();
        if (_lightIndex is { } removed && EditorWidgets.Action("Remove light", EditorTone.Danger))
            Try(() => MutateSettings("Remove light", () =>
            {
                ScenePresentationEditing.RemoveLight(_editScene, _lightKind, removed);
                _lightDraft = null;
                _lightIndex = null;
                Report("Light removed");
            }));
    }

    private bool AssetCombo(string label, string empty, ref string? value, bool hdr)
    {
        if (!EditorWidgets.BeginCombo(label, string.IsNullOrEmpty(value) ? empty : value)) return false;
        var previous = value;
        if (EditorWidgets.SelectionRow(empty, value is null)) value = null;
        foreach (var image in _images)
            if (ProjectAssets.IsSkybox(image) == hdr && EditorWidgets.SelectionRow(image, image == value)) value = image;
        ImGui.EndCombo();
        return previous != value;
    }
}
