using System.Diagnostics;
using System.Numerics;
using ImGuiNET;
using Vultured.Logic;

namespace Vultured.Editor;

internal sealed partial class EditorApp : Application
{
    private readonly Workspace _project;
    private ProjectSettings _projectHeader;
    private readonly ProjectAssets _assets;
    private readonly GraphicsOwner _graphicsOwner;
    /// <summary>What draws <see cref="_editScene"/>.</summary>
    private SceneGraphics _graphics => _tuned?.Graphics ?? _graphicsOwner.Current;
    private readonly ScriptSources _sources;
    private readonly Camera _viewCamera = new() { IgnoresParallax = true };
    private EditHistory _history;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly bool _automated;
    /// <summary>What <c>--debug-view</c> asked of the scene view, until another is chosen. The App view keeps what the game sets.</summary>
    private DebugView? _startupDebugView;
    private readonly string[] _startupAdditive;
    /// <summary>The scene the panels show and edit: the open one, or in Play the running one. <see cref="Authored"/> is the open one always.</summary>
    private Scene _editScene;
    private string _sceneName;
    private string _revision;
    private EditorSelection _selection = new();
    private bool _dirty => _history.IsDirty;
    private bool _changedOnDisk;
    private double _nextCheck;
    private string _status = "Ready";
    private bool _statusError;
    private Task? _job;
    private Action? _finishJob;
    private ScenePlayer? _play;
    private PlayInput? _playInput;
    private PlayClock? _playClock;
    private PlayWindow? _playWindow;
    /// <summary>Escape gave up the typing in a field of several nodes; the panels are drawn before it is taken back.</summary>
    private bool _cancelEdit;
    private bool _advancePlay;
    private readonly bool _playOnStart;
    private ScriptChangeWatcher? _scriptWatcher;
    private ScriptChangeWatcher? _assetWatcher;
    private Task<ScriptArtifact>? _scriptJob;
    private FlyCameraController? _fly;
    private string[] _scriptTypes = [];

    private sealed class GraphicsOwner(SceneGraphics current) : IDisposable
    {
        public SceneGraphics Current { get; set; } = current;
        public void Dispose() => Current.Dispose();
    }

    /// <param name="console">Receives the log; the caller routes <see cref="Log"/> to it, from before the window opens.</param>
    public EditorApp(Workspace project, string scene, EditorConsole console, ApplicationOptions options,
        string[]? additive = null, bool playOnStart = false, string? bakeReflections = null, string? language = null) : base(options with { DebugView = null })
    {
        _console = console;
        _problemFile = new ProblemFile(project);
        _playProblems = new PlayProblems(project, _problems);
        _playOnStart = playOnStart;
        _reflectionOutput = bakeReflections;
        _previewLanguage = language;
        _project = project;
        _files = new SceneFiles(project);
        OpenProblemFile();
        _projectHeader = project.Settings;
        _automated = options.FrameLimit is not null;
        _startupDebugView = options.DebugView;
        _startupAdditive = additive ?? [];
        _assets = new ProjectAssets(project.Assets);
        _graphicsOwner = Own(new GraphicsOwner(new SceneGraphics(_assets, Device, Renderer)));
        _sources = new ScriptSources(project);
        var file = project.Load(scene);
        _sceneName = file.Name;
        ClearOverlays();
        _editScene = Scene = file.Scene;
        _revision = file.Revision;
        _history = CreateHistory(file.Scene);
        ShowStats = false;
    }

    internal override Silk.NET.Input.IInputContext ScriptInput => Session.Input ?? _playInput ?? Input;
    protected override Camera RenderCamera => _play is null ? _viewCamera : PlayCamera;

    internal override void UpdateUnderwater(IReadOnlyList<Scene> scenes, Vector3 camera)
    {
        if (_play is null) base.UpdateUnderwater(scenes, camera);
    }
    protected override IReadOnlyList<Scene> AdditiveScenes => _play?.Additive ?? [];
    protected override void OnDrawOverlay()
    {
        if (_advancePlay) _play?.DrawLoading();
    }
    protected override bool AdvanceTimeOfDay => false;
    internal override IWindowBackend WindowBackend => (IWindowBackend?)_playWindow ?? base.WindowBackend;
    internal override Time GameTime => _playClock?.Time ?? Time;
    /// <summary>The viewport keeps its own size, and panels share the frame with the game.</summary>
    internal override bool HoldsQuality => true;
    internal override float? SimulationDelta => _advancePlay && _play?.Sharpening != true ? _playClock?.Time.Delta : null;
    internal override double SimulationSeconds => _playClock?.Time.Total ?? Time.Total;
    internal override bool UseSimulationDeltaForVideos => true;
    internal override void BeginCanvasFrame() { } // The editor chooses whether to retain the paused HUD after reading controls.

    private (Scene Scene, long Version, EditorSelection Selection, long Revision)? _selectedSource;
    private Node[] _selectedNodes = [];

    /// <summary>The selected nodes of the edited scene in the order of its tree. The scene is walked again only after an edit or another selection.</summary>
    private Node[] SelectedNodes()
    {
        if (_selection.Ids.Count == 0) return [];
        (Scene, long, EditorSelection, long)? source = SceneVersion is { } version ? (_editScene, version, _selection, _selection.Revision) : null;
        if (source is not null && source == _selectedSource) return _selectedNodes;
        _selectedSource = source;
        return _selectedNodes = [.. SceneEditing.Traverse(_editScene.Root).Where(node => _selection.Ids.Contains(node.Id))];
    }
    private bool Editing => _job is null && _play is null && _drop is null && !_gitChangesWorktree;

    protected override void OnLoad()
    {
        _graphics.Bind(_editScene);
        _graphics.ApplyTerrain(_editScene);
        foreach (var name in _startupAdditive)
            if (!name.Equals(_sceneName, StringComparison.OrdinalIgnoreCase) && _additiveScenes.Add(name))
                _openScenes.Add(name, ReadDocument(name));
        if (_additiveScenes.Count > 0) _additiveScenes.Add(_sceneName);
        if (EditingPrefab)
        {
            _framePrefab = true;
            _prefabTrail.Add(_projectHeader.StartupScene);
        }
        _prefabModeStamp = PrefabModeState.Stamp(_project);
        RefreshOverlays();
        Window.FileDrop += ImportDroppedFiles;
        ResetView();
        LoadEditorSettings();
        OpenRecovery();

        LoadViewBookmarks();
        StyleEditor();
        CreateViewports();
        if (Input.Mice.Count > 0 && Input.Keyboards.Count > 0)
        {
            _fly = new FlyCameraController(_viewCamera, Input)
            {
                UpKey = Silk.NET.Input.Key.E,
                DownKey = Silk.NET.Input.Key.Q,
                // Alt+right zooms instead of flying.
                MouseBlocked = () => !_sceneHovered || _transformDrag is not null || _marquee is not null
                    || _navigation != NavigationDrag.None || ImGui.GetIO().KeyAlt,
                // WASD/QE fly only while the right button looks around from the Scene View.
                KeyboardBlocked = () => ImGui.GetIO().WantTextInput || _fly?.Looking != true,
                GamepadBlocked = () => Ui.WantsGamepad || _play is not null,
            };
        }
        Window.Closing += () =>
        {
            SaveWindowFiles();
            Try(SaveRig);
            if (!_automated && !_allowClose)
            {
                CommitTransformDrag();
                if (_live?.Changes.List().Count > 0 || _offered is not null)
                {
                    // What Play changed waits for an answer first.
                    Window.IsClosing = false;
                    _stopPlay = _play is not null;
                    return;
                }
                CommitTerrainStroke();
                MarkMissingFiles();
                if (UnsavedWork().Count > 0)
                {
                    Window.IsClosing = false;
                    _confirmClose = true;
                    return;
                }
            }
            _cleanClose = true;
        };
        RefreshLists();
        OfferRecovery();
        OpenPlayLink();
        if (_playOnStart) StartPlayOnLoad();
        else if (_preferences.AutoCompile || _scriptFiles.Length == 0) CheckScripts();
        Try(ImportAssets);
        _scanProject = true;
        try
        {
            _scriptWatcher = new ScriptChangeWatcher(_project.Assets);
            // C# files under Assets/ are scripts: the script watcher compiles them, and they never import.
            _assetWatcher = new ScriptChangeWatcher(_project.Assets, relevant: path =>
                !Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase));
            _sceneWatcher = new ScriptChangeWatcher(Path.Combine(_project.PathOnDisk, "Scenes"), relevant: path => path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase));
            _shaderWatcher = new ScriptChangeWatcher(_project.Assets, relevant: path => ShaderAsset.Is(path) || path.EndsWith(ShaderAsset.WebExtension, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Report($"Could not watch project files: {error.Message}", error: true);
        }
    }

    protected override void OnBeforeUpdate()
    {
        HideAnimatorPreview();
        FinishBackgroundJob();
        UpdateScriptCompile();
        UpdatePlayTuning();
        UpdateSourceControl();
        CheckDisk();
        UpdateAutosave();
        UpdateProblems();
        UpdateAudioPreview();

        StyleEditor();
        // Floating dock groups are laid out during NewFrame, before the editor draws its panels.
        ImGui.GetStyle().FramePadding = EditorDock.TabPadding;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Compact, ImGui.GetFontSize()));
        FinishTerrainEdit(ImGui.IsAnyItemActive());
        HandleShortcuts();
        DrawDock();
        DrawToolbar();
        DrawHierarchy();
        DrawInspector();
        var viewportStart = Stopwatch.GetTimestamp();
        DrawViewport();
        Renderer.Timings.Lap("Editor viewport", viewportStart);
        DrawAssetsPanel();
        DrawBakePanel();
        DrawHistory();
        if (Editing) Try(DrawGuiLayout);
        if (Editing) Try(DrawTilePalette);
        Try(DrawSlicer);
        Try(DrawRigWindow);
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            EndAssetDrag();
            _draggedScript = null;
        }
        if (_cancelEdit)
        {
            _cancelEdit = false;
            if (_play is null) Try(() => _history.CancelGesture(_editScene, Restore));
        }
        if (_play is not null) DrawPlayShaders();
        var sourceControlStart = Stopwatch.GetTimestamp();
        DrawSourceControl();
        Renderer.Timings.Lap("Editor source control", sourceControlStart);
        DrawConsole();
        DrawProblems();
        DrawTests();
        DrawSessions();
        DrawMixer();
        DrawStrings();
        DrawDialogue();
        DrawStatus();
        DrawPreferences();
        DrawPlacement();
        DrawFace();
        DrawAnimator();
        DrawLogic();
        DrawConfirmations();
        DrawProfiler();
        DrawFrameDebugger();
        ImGui.PopStyleVar();

        Audio.SetPaused(_playClock?.Paused == true);
        _advancePlay = AdvancePlay();
        if (_advancePlay || _play is null) Canvas.BeginFrame();
        if (_play is not null) Canvas.SetFrameSize(GameSize);
        if (SimulationDelta is { } delta) Scene.Rendering.TimeOfDay?.Advance(delta);
        Renderer.SimulatedSeconds = SimulationSeconds;
    }

    internal override void OnDebugUiRendered() => EditorDock.DrawTabUnderlines(Scale);

    private void StartPlayOnLoad()
    {
        if (EditingPrefab) throw new InvalidOperationException("A prefab cannot be played. Open a scene that uses it.");
        EnterPlay(CompileScripts().GetAwaiter().GetResult(), CapturePlayScenes());
    }

    protected override void OnUpdate()
    {
        if (_advancePlay && _play is { } play && _playClock is { } clock)
        {
            try
            {
                play.AdvanceLoading();
                var waiting = play.Sharpening;
                play.Update(clock.Time);
                if (!waiting) clock.CompleteFrame();
                if (_playWindow?.QuitRequested == true)
                {
                    StopPlay();
                    Report("The game quit");
                }
            }
            // The filter runs before the script's context ends, so the problem can name the node.
            catch (Exception error) when (ScriptContext.Blame(error))
            {
                Session.Fail(error);
                FailPlay(error);
            }
        }
        else if (Session.Input is null) _play?.SkipInput();
        Try(() => UpdateCanvasPreview(_play is null ? _editScene : null));
        if (_play is null)
        {
            ShowWind(_editScene);
            Try(() => _graphics.FollowTerrain(_editScene));
            UpdatePlacement(Time.Delta);
            UpdateAssetImport();
            if (_previewNode is { } preview && (!_componentAccordions.IsOpen(ComponentEditing.Find("animator"))
                || _selection.Ids.Count != 1 || preview.Id != _selection.Active))
                ResetAnimationPreview();
            Try(UpdatePresentationPreview);
        }
        SyncSceneViewState();
        SyncPrefabMode();
        Try(ShowAnimatorPreview);
        Try(ShowAvatarPreview);
        PrepareViews();
    }

    protected override void OnUnload()
    {
        HideAnimatorPreview();
        if (_automated && _playInput is { } input)
            Log.Info($"Game cursor: {(input.Captured ? "captured" : "free")}, fullscreen: {(_gameFullscreen.Active ? "on" : "off")}");
        _playInput?.Dispose();
        _drop?.Placement.Dispose();
        SaveEditorSettings();
        // This also runs while an exception unwinds, and then the copies must stay.
        CloseRecovery(_cleanClose);
        _bakeJob?.Cancel.Cancel();
        SaveDock();
        _scriptWatcher?.Dispose();
        _assetWatcher?.Dispose();
        CloseProblems();
        CloseTests();
        _playLink?.Dispose();

        Window.FileDrop -= ImportDroppedFiles;

        StopAudioPreview();
        _shutdown.Cancel();
        CloseSessions();
        foreach (var task in new Task?[] { _job, _scriptJob, _bakeJob?.Task, _assetImport })
        {
            try { task?.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException) { Log.Warning(error.Message); }
        }
        _bakeJob?.Cancel.Dispose();
        _shutdown.Dispose();
        EndSession();
        if (_automated && _playClock is { } clock)
            Log.Info($"Play frames: {clock.Time.FrameCount}, paused: {clock.Paused}");
        _play?.Dispose();
        if (_automated)
        {
            Log.Info($"Cursor: {string.Join(", ", Input.Mice.Select(mouse => mouse.Cursor.CursorMode))}");
            // Scripted UI runs (--input-script) check navigation and tools against these lines.
            Log.Info(FormattableString.Invariant(
                $"Scene view: camera {_viewCamera.Position:F2}, pivot {_viewPivot:F2}, tool {_transformTool}, {_pivotMode}, {(_localAxes ? "Local" : "Global")}"));
            if (View2D) Log.Info(FormattableString.Invariant($"2D mode: zoom {SceneView2D.Zoom(_viewCamera, _sceneViewSize.Y, _pixelsPerUnit):0.###}, snap {_sceneViewState.Snap2D}, {_pixelsPerUnit:0.###} pixels per unit"));
            foreach (var node in SelectedNodes())
                Log.Info(FormattableString.Invariant($"Selected: {node.Name} at {node.WorldMatrix.Translation:F2}, children {node.Children.Count}"));
            Log.Info($"Nodes: {SceneEditing.Traverse(Authored.Root).Count()}, undo steps: {_history.Position}");
            if (_visibleInspector is { } page) Log.Info($"Inspector: {page}");
            if (_selectedScript is not null) Log.Info($"Asset: {_selectedScript}");
            else if (_selectedAsset is not null) Log.Info($"Asset: {ProjectFolder(_selectedAsset)}");
        }
    }

    private void StartScriptCompile(bool force = false) =>
        _scriptJob = Task.Run(() => CompileScripts(force), _shutdown.Token);

    private void UpdateScriptCompile()
    {
        if (_scriptJob is { IsCompleted: true } completed)
        {
            _scriptJob = null;
            _compiledTypes = null;
            _scanProject = true;
            Try(() =>
            {
                ScriptArtifact artifact;
                try { artifact = completed.GetAwaiter().GetResult(); }
                catch (ScriptCompileException error)
                {
                    Report($"The scripts do not compile. {ScriptDiagnostics.Summary(error.Problems)}", error: true, details: error.Message);
                    return;
                }
                var assembly = new ScriptAssembly(artifact.Assembly);
                try { (_scriptTypes, _scriptFields, _logicTypes) = (assembly.Types, assembly.DescribeFields(), [.. LogicType.BuiltIn, .. assembly.DescribeLogic()]); }
                finally { assembly.Unload(); }
                _compiledTypes = _scriptTypes;
                ReportUnusedScriptValues();
                var done = $"Compiled {_scriptTypes.Length} behaviour type{(_scriptTypes.Length == 1 ? "" : "s")}.";
                var compiled = $"{done} {artifact.Diagnostics}".TrimEnd();
                // The status bar belongs to the game while it runs, which goes on with the old scripts.
                if (_play is null) Report(done, details: compiled);
                else Log.Info(compiled);
            });
        }
        if (_scriptJob is not null || _job is not null || _scriptWatcher?.TakeReady() != true) return;
        Try(RefreshScriptFiles);
        if (_preferences.AutoCompile) StartScriptCompile();
    }

    private void MutateNode(string name, Node node, Action action, bool mergeUndo = false) =>
        Mutate(name, action, mergeUndo, nodes: [node]);

    private void MutateSettings(string name, Action action, bool mergeUndo = false) =>
        Mutate(name, action, mergeUndo, settingsOnly: true);

    private void Mutate(string name, Action action, bool mergeUndo = false,
        IReadOnlyList<Node>? nodes = null, bool settingsOnly = false)
    {
        if (settingsOnly && EditingPrefab) throw new InvalidOperationException("Close the prefab to change the settings of a scene.");
        if (_play is not null)
        {
            Tune(name, action, nodes, settingsOnly);
            if (!mergeUndo) _activeField = null;
            return;
        }
        CommitTerrainStroke();
        var start = Stopwatch.GetTimestamp();
        var before = SceneEditState.Capture(_editScene, nodes, settingsOnly);
        var prefab = EditingPrefab ? _editScene.Root.Children.First(node => !node.Transient).Id : (Guid?)null;
        using var carry = new ScatterCarry(_editScene, ScatterCarry.Has(_editScene) ? Renderer.Terrain?.Heightfield : null);
        try
        {
            action();
            if (ScatterCarry.Has(_editScene) && _editScene.Landscape!.EditLayers is not null) _graphics.ApplyTerrain(_editScene);
            if (prefab is { } root)
            {
                PrefabDocument.Adopt(_editScene, root);
                AddPreviewLight();
            }
            var after = SceneEditState.Capture(_editScene, nodes, settingsOnly);
            foreach (var (key, fields) in carry.Before) before.TryAdd(key, fields);
            foreach (var (key, fields) in carry.After) after.TryAdd(key, fields);
            if (!mergeUndo) _history.EndGesture();
            _history.Record(name, before, after, name);
        }
        catch
        {
            foreach (var (key, fields) in carry.Before) before.TryAdd(key, fields);
            if (nodes is not null || settingsOnly) before.Complete(_editScene, hasSettings: settingsOnly);
            Restore(before.ToSceneJson());
            throw;
        }
        finally
        {
            if (!mergeUndo) _activeField = null;
            RecordHistoryTime(start);
        }
    }

    private void Undo(bool redo)
    {
        // In the middle of a stroke, undo takes that stroke back.
        CommitTerrainStroke();
        if (redo ? _history.CanRedo : _history.CanUndo)
            JumpHistory(_history.Position + (redo ? 1 : -1));
    }

    private void JumpHistory(int position)
    {
        var start = Stopwatch.GetTimestamp();
        try { _history.Jump(position, _editScene, Restore, (layer, sculpt) =>
        {
            _editScene.Landscape = _editScene.Landscape!.WithSculpt(layer, sculpt);
            _graphics.ApplyTerrain(_editScene);
        }); }
        finally { RecordHistoryTime(start); }
    }

    private void RecordHistoryTime(long start) =>
        Renderer.Timings.Add("CPU", "Editor history", Stopwatch.GetElapsedTime(start).TotalMilliseconds, includeWarmup: true);

    private void Restore(string json)
    {
        ResetAnimationPreviews();
        DropHandles();
        _colliderMeshes.Clear();
        _transformDrag = null;
        _dropPreview = null;
        _marquee = null;
        var restored = Workspace.Decode(json);
        _project.LoadBakes(restored);
        try
        {
            _graphics.Bind(restored);
            _graphics.ApplyTerrain(restored, replaces: _editScene);
        }
        catch
        {
            _graphics.ReleasePaint(restored.Root);
            throw;
        }
        ClearOverlays();
        _graphics.ReleasePaint(_editScene.Root);
        _editScene = Scene = restored;
        RefreshOverlays();
        PruneSelection();
        _renaming = null;
        _renameFocus = false;
        _activeField = null;
        // The brush stays in hand: this is still the same terrain.
        if (_terrainEdit is not null && restored.Landscape is not null) _terrainEdit = new(restored);
        _ramp = null;
        _lastPaint = null;
        _textureSample = null;
    }

    private void PruneSelection()
    {
        var existing = SceneEditing.Traverse(_editScene.Root).Select(node => node.Id).ToHashSet();
        _selection.Retain(existing);
        foreach (var cached in _colliderMeshes.Keys.Where(id => !existing.Contains(id)).ToArray())
            _colliderMeshes.Remove(cached);
    }

    private void Save() => Report(SaveOpenScene() ? $"Saved {_sceneName}" : "No changes to save");

    private bool SaveOpenScene()
    {
        CommitTerrainStroke();
        _history.FileMissing = !_files.Exists(_sceneName);
        if (!_dirty) return false;
        EndAnimatorPreview();
        _revision = _project.Save(_sceneName, Authored, _revision);
        _history.MarkSaved(Authored);
        _changedOnDisk = false;
        return true;
    }

    private void Load(string name)
    {
        var file = _project.Load(name);
        ResetAnimationPreviews();
        StopAudioPreview();
        _graphics.Bind(file.Scene);
        _graphics.ApplyTerrain(file.Scene);
        ClearOverlays();
        _editScene = Scene = file.Scene;
        _revision = file.Revision;
        _history = CreateHistory(file.Scene);
        _changedOnDisk = false;
        var changedScene = _sceneName != name;
        _sceneName = name;
        if (changedScene)
        {
            _selection.Replace();
            ResetView();
            LoadViewBookmarks();
        }
        else PruneSelection();
        _renaming = null;
        _renameFocus = false;
        _activeField = null;
        _transformDrag = null;
        _dropPreview = null;
        _marquee = null;
        DropHandles();
        _colliderMeshes.Clear();
        RefreshOverlays();
        RefreshLists();
        Report($"Opened {name}");
    }

    private void CheckDisk()
    {
        // Loading the scene would drop the stroke that the pointer holds.
        if (!Editing || _transformDrag is not null || _brushStroke is not null || _terrainStroke is not null || Time.Total < _nextCheck) return;
        _nextCheck = Time.Total + 1;
        Try(() => _projectHeader = _project.Settings);
        Try(() =>
        {
            var revision = _files.Revision(_sceneName);
            _history.FileMissing = revision is null;
            var known = _changedOnDisk;
            // Loading takes this back, and a file that cannot be read keeps it.
            _changedOnDisk = revision != _revision;
            if (revision is null)
            {
                if (!known) Report($"{_sceneName} was removed from disk. Save to write it again.", error: true);
            }
            else if (_changedOnDisk && !_dirty) _files.Follow(_sceneName, revision, () => Load(_sceneName));
            else if (_changedOnDisk && !known) Report($"{_sceneName} changed on disk. Reload to use the external version.", error: true);
        });
        CheckInactiveScenes();
    }

    private void ResetView()
    {
        // The 3D view to go back to from the 2D mode belongs to the scene that was open.
        _pose3D = null;
        SceneViewPose.Read(_editScene.MainCamera).Apply(_viewCamera);
        _viewPivot = _viewCamera.Position + _viewCamera.Forward * 6;
    }

    private void StartPlay() => StartPlay(null);

    /// <param name="replay">A recording to replay, and from where it is shown.</param>
    private void StartPlay((SessionRecording Recording, double At)? replay)
    {
        CommitTerrainStroke();
        ResetAnimationPreviews();
        StopAudioPreview();
        UpdateAutosave(force: true);
        var snapshots = CapturePlayScenes();
        BeginJob(CompileForPlay, artifact => EnterPlay(artifact, snapshots, replay), "Preparing scripts for Play…");
    }

    private Dictionary<string, string> CapturePlayScenes()
    {
        var snapshots = _openScenes.ToDictionary(pair => pair.Key, pair => SceneSerializer.Save(pair.Value.Scene),
            StringComparer.OrdinalIgnoreCase);
        snapshots[_sceneName] = SceneSerializer.Save(_editScene);
        return snapshots;
    }

    private void EnterPlay(ScriptArtifact artifact, Dictionary<string, string> snapshots, (SessionRecording Recording, double At)? replay = null)
    {
        var settings = _project.Settings;
        var actions = _project.ReadInputMap(settings);
        _playInput = new PlayInput(Input);
        // Before the scripts start: they read and set this clock as App.Time.
        _playClock = new PlayClock(Time.FixedStep);
        var window = settings.Window ?? new();
        _playWindow = new PlayWindow(new() { Title = settings.Name, Resolution = new(window.Width, window.Height), VSync = window.VSync },
            _gameFullscreen, () => GameSize / Canvas.Scale, base.WindowBackend, message => Report(message));
        var saves = EditorTools.SaveStorage(settings);
        Scene Read(string name) => snapshots.TryGetValue(name, out var saved)
            ? _project.Prefabs.Resolve(Workspace.Decode(saved)) : _project.Load(name).Scene;
        ScenePlayer Create()
        {
            var session = new ScenePlayer(this, _assets, _project.ListScenes(), name =>
            {
                var scene = Read(name);
                if (snapshots.ContainsKey(name)) _project.LoadBakes(scene);
                ComponentEditing.ValidateScene(scene, _assets);
                return scene;
            }, artifact.Assembly, scene =>
            {
                Scene = scene;
                // Its scripts have started and may show the arrows themselves.
                if (_showWind) ShowWind(scene);
                Renderer.ResetScreenSpaceHistory();
            }, saves, settings.Layers, settings.Input, actions, window, settings.Audio,
                settings.StartOptions(), settings.Quality?.Tiers, localization: _project.ReadLocalization(settings, _previewLanguage));
            _playWindow!.Begin(session.Window.Saved);
            _playProblems.Begin(session);
            return session;
        }

        ScenePlayer? session = null;
        try
        {
            BeginPlaySession(new(settings.Name, saves, Create), replay);
            session = Create();
            if (Session.Tape is { } tape) session.Start(tape.Start);
            else session.Start(_sceneName, AdditiveSceneFiles().Select(file => file.Name));
            if (PlayerOptions.AutoQuality) Log.Info("Automatic quality does not run in the editor, whose panels share the frame with the game. The exported game has it.");
        }
        catch (Exception error)
        {
            _playProblems.Fail(error);
            _playProblems.Collect();
            _playProblems.Player = null;
            ShowProblems();
            EndSession();
            session?.Dispose();
            _playInput.Dispose();
            _playInput = null;
            _playClock = null;
            _playWindow = null;
            Scene = _editScene;
            throw;
        }

        _play = session;
        BeginTuning(session, Read);
        _viewportOpen = _focusViewport = true;
        _transformDrag = null;
        DropHandles();
        Report("Edits change the running game. Stop asks which to keep.");
    }

    private void StopPlay()
    {
        CommitTransformDrag();
        _playProblems.Collect();
        EndSession();
        _play?.Dispose();
        _play = null;
        _playProblems.Player = null;
        // The game took the fonts of its session with it.
        _previewTextsSource = null;
        // Behaviours may have captured the cursor; the editor takes it back whatever they did.
        _playInput?.Dispose();
        _playInput = null;
        _playClock = null;
        _playWindow = null;
        Audio.SetPaused(false);
        _advancePlay = false;
        var changes = EndTuning();
        Scene = _editScene;
        _graphics.ApplyTerrain(Scene);
        Renderer.ResetScreenSpaceHistory();
        // Scripts may have saved assets during Play, such as meshes from App.SaveMeshAsset.
        RefreshLists();
        Report("Returned to editing");
        Try(() => OfferChanges(changes));
    }

    private void BeginJob<T>(Func<Task<T>> work, Action<T> completed, string status)
    {
        var job = Task.Run(work, _shutdown.Token);
        _job = job;
        _finishJob = () => completed(job.GetAwaiter().GetResult());
        Report(status);
    }

    private void FinishBackgroundJob()
    {
        if (_job?.IsCompleted != true) return;
        _job = null;
        var finished = _finishJob!;
        _finishJob = null;
        Try(finished);
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) { Report(error.GetBaseException().Message, error: true); }
    }

    /// <summary>Shows <paramref name="message"/> in the status bar and logs it, or <paramref name="details"/> when given, to the console.</summary>
    private void Report(string message, bool error = false, string? details = null)
    {
        _status = message;
        _statusError = error;
        Log.Write(error ? LogLevel.Error : LogLevel.Info, details ?? message);
    }

    /// <summary>Stops Play for an exception of the game, and says which script and object it came from.</summary>
    private void FailPlay(Exception error)
    {
        var problem = _playProblems.Fail(error);
        StopPlay();
        ShowProblems();
        Report($"Play stopped: {problem.Brief()}", error: true, details: error.GetBaseException().ToString());
    }

    private void ReportFailure(Exception error) =>
        Report(error.GetBaseException().Message, error: true, details: error.GetBaseException().ToString());
}
