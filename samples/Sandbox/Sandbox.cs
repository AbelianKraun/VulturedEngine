using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// Hosts one <see cref="DemoScene"/> at a time. A switch (from the "Scene" list in the Vultured window, or every
/// <c>--cycle-scenes</c> frames) unloads the current scene completely, waits for the GPU so its resources are really
/// freed, logs how many GPU allocations are still live, and loads the next one.
/// </summary>
internal sealed partial class Sandbox(SandboxOptions options, SceneBatch? batch = null)
    // Every run of a batch has its own input script, some none.
    : Application(batch is null ? options.ToApplication() : options.ToApplication() with { InputScript = "" })
{
    private DemoScene? _current;
    private int _currentIndex = -1;
    private int _requestedIndex = -1;
    private long _framesInScene;
    private bool _gamepadMenu;
    private bool _broken;

    /// <summary>The options of the run under way.</summary>
    public SandboxOptions Options { get; private set; } = options;
    public SharedAssets Shared { get; private set; } = null!;
    public FlyCameraController CameraController { get; private set; } = null!;

    protected override void OnLoad()
    {
        Shared = Own(new SharedAssets(Device));
        foreach (var keyboard in Input.Keyboards)
            keyboard.KeyDown += (_, key, _) =>
            {
                if ((Options.Deterministic && Options.InputScript is null) || Gui.WantsKeyboard) return;
                if (key == Key.Escape) Window.Close();
                else if (!Ui.WantsKeyboard && Session.Input is null) _current?.KeyDown(key);
            };
        Session.Stage = this;
        if (batch is null) SwitchTo(SceneRegistry.IndexOf(Options.Scene));
        else PlayNext();
    }

    /// <summary>Loads the scene of the batch's next run that can load, or ends the application after the last one.</summary>
    private void PlayNext()
    {
        while (batch!.Next() is { } next)
        {
            BeginRun(next.ToApplication());
            Options = next;
            // Nobody watches: the frames of a fixed clock need not wait for the display. Scripts still read the option they asked for.
            Renderer.VSync = false;
            try
            {
                SwitchTo(SceneRegistry.IndexOf(next.Scene));
                batch.Loaded();
                return;
            }
            catch (Exception error) { EndPlayed(error); }
        }
        Window.Close();
    }

    /// <summary>Unloads the run's scene and writes down how the run went. A scene that cannot unload ends the batch.</summary>
    private void EndPlayed(Exception? error = null)
    {
        if (error is null) batch!.Played();
        LeaveSession();
        var validation = 0;
        try { validation = EndRun(UnloadCurrent); }
        catch (Exception unload)
        {
            _broken = true;
            batch!.Finish(Time.FrameCount, validation, Device.Allocator.LiveAllocations, error ?? unload);
            throw;
        }
        batch!.Finish(Time.FrameCount, validation, Device.Allocator.LiveAllocations, error);
    }

    internal override void OnFrameLimit()
    {
        if (batch is null)
        {
            base.OnFrameLimit();
            return;
        }
        EndPlayed();
        PlayNext();
    }

    internal override bool OnFrameFailed(Exception error)
    {
        if (batch is null || _broken) return false;
        EndPlayed(error);
        PlayNext();
        return true;
    }

    protected override void OnBeforeUpdate()
    {
        if (Options.CycleScenes is { } every && _framesInScene >= every)
            _requestedIndex = (_currentIndex + 1) % SceneRegistry.Factories.Length;
        if (_requestedIndex < 0) return;
        LeaveSession();
        SwitchTo(_requestedIndex);
    }

    protected override void OnUpdate()
    {
        _framesInScene++;

        if (ShowStats) DrawSceneList();
        if (!Options.Deterministic && _current!.FreeCamera) CameraController.Update(Time.UnscaledDelta);
        _current!.Update(Time.Delta);
    }

    protected override void OnUnload()
    {
        LeaveSession();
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
        Scene.Rendering.RayTracing.BuildGeometry = Options.RtGeometry;
        if (Options.NoFxaa) Scene.Rendering.PostProcessing.Fxaa = false;
        if (Options.Exposure is { } exposure) Scene.Rendering.Exposure = exposure;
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
