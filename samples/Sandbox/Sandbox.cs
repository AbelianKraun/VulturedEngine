using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// Hosts one <see cref="DemoScene"/> at a time. A switch (from the "Scene" list in the Vultured window, or every
/// <c>--cycle-scenes</c> frames) unloads the current scene completely, waits for the GPU so its resources are really
/// freed, logs how many GPU allocations are still live, and loads the next one.
/// </summary>
internal sealed class Sandbox(ApplicationOptions appOptions, SandboxOptions options) : Application(appOptions)
{
    private DemoScene? _current;
    private int _currentIndex = -1;
    private int _requestedIndex = -1;
    private long _framesInScene;
    private bool _gamepadMenu;

    public SandboxOptions Options => options;
    public SharedAssets Shared { get; private set; } = null!;
    public FlyCameraController CameraController { get; private set; } = null!;

    protected override void OnLoad()
    {
        Shared = Own(new SharedAssets(Device));
        foreach (var keyboard in Input.Keyboards)
            keyboard.KeyDown += (_, key, _) =>
            {
                if ((options.Deterministic && options.InputScript is null) || Gui.WantsKeyboard) return;
                if (key == Key.Escape) Window.Close();
                else if (!Ui.WantsKeyboard) _current?.KeyDown(key);
            };
        SwitchTo(SceneRegistry.IndexOf(options.Scene));
    }

    protected override void OnBeforeUpdate()
    {
        if (options.CycleScenes is { } every && _framesInScene >= every)
            _requestedIndex = (_currentIndex + 1) % SceneRegistry.Factories.Length;
        if (_requestedIndex >= 0) SwitchTo(_requestedIndex);
    }

    protected override void OnUpdate()
    {
        _framesInScene++;

        if (ShowStats) DrawSceneList();
        if (!options.Deterministic && _current!.FreeCamera) CameraController.Update(Time.UnscaledDelta);
        _current!.Update(Time.Delta);
    }

    protected override void OnUnload()
    {
        UnloadCurrent();
        Log.Info($"All scenes unloaded: {Device.Allocator.LiveAllocations} live GPU allocations.");
    }

    private void SwitchTo(int index)
    {
        UnloadCurrent();
        Time.Scale = 1;
        var live = Device.Allocator.LiveAllocations;

        Scene.CreateCamera("Main Camera", new Vector3(0, 0, 3), new Vector3(0, 0, 2), new CameraSettings { Main = true });
        Scene.CreateSun(DirectionalLightSettings.DefaultDirection, DirectionalLightSettings.Daylight);
        Scene.Rendering.RayTracing.BuildGeometry = options.RtGeometry;
        if (options.NoFxaa) Scene.Rendering.PostProcessing.Fxaa = false;
        if (options.Exposure is { } exposure) Scene.Rendering.Exposure = exposure;
        CameraController = CreateFlyCamera();
        _current = SceneRegistry.Factories[index]();
        _currentIndex = index;
        _requestedIndex = -1;
        _framesInScene = 0;
        _current.Load(this);
        Log.Info($"Scene '{_current.Name}' loaded ({live} live GPU allocations before it).");
    }

    private void UnloadCurrent()
    {
        if (_current is null) return;
        Scene.Clear();
        Scene.SortingLayers = new(); // Each demo sets its own, as a project would.
        Audio.Reset();
        DebugDraw.Lines.Clear();
        Renderer.Terrain = null;
        _current.Unload();
        Renderer.ReleaseSceneResources();
        _current = null;
        Device.WaitIdle(); // Runs the deferred destruction now, so the allocation count below is exact.
    }

    /// <summary>Adds the scene list to the top of the built-in Vultured window.</summary>
    private void DrawSceneList()
    {
        // Same placement as the Vultured window's own first use, which this Begin reaches first.
        ImGui.SetNextWindowPos(new Vector2(10, 10), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new Vector2(300, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Vultured"))
        {
            var selected = _currentIndex;
            var entries = SceneRegistry.Entries;
            if (Ui.WantsGamepad && !_gamepadMenu)
            {
                ImGui.SetWindowFocus();
                ImGui.SetKeyboardFocusHere();
                ImGui.SetNavCursorVisible(true);
            }
            if (ImGui.BeginCombo("Scene", entries[selected].Name))
            {
                for (var i = 0; i < entries.Length; i++)
                {
                    if (ImGui.Selectable(entries[i].Name, i == selected)) selected = i;
                    if (i == selected) ImGui.SetItemDefaultFocus();
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(entries[i].Description);
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(entries[_currentIndex].Description);
            if (selected != _currentIndex) _requestedIndex = selected;
            _current!.DrawStats();
            ImGui.Separator();
        }
        ImGui.End();
        _gamepadMenu = Ui.WantsGamepad;
    }
}
