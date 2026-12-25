using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// The panels on the running game: during Play the hierarchy, the inspector and the gizmos show and change the scene that
/// runs, and when it stops the user chooses which of those changes the edited scene keeps.
/// </summary>
internal sealed partial class EditorApp
{
    private const string KeepDialog = "Keep changes from Play?";

    /// <summary>The open scene while the panels show the running one; null outside of Play.</summary>
    private Scene? _authoredScene;
    private Scene Authored => _authoredScene ?? _editScene;

    /// <summary>The running scene that the panels show; null while none runs.</summary>
    private (string Name, SceneGraphics Graphics, SceneRuntime Runtime)? _tuned;
    private string _tunedName = "";
    private LiveEditing? _live;
    private bool _stopPlay;
    private bool _refreshAssets;

    /// <summary>The changes of the last Play that wait for an answer, with whether each is ticked.</summary>
    private List<(PlayChange Change, bool Keep)>? _offered;

    private Camera? _freeCamera;
    private FlyCameraController? _freeFly;

    private bool Tuning => _tuned is not null && _play?.Sharpening == false;
    private bool CanInspect => Editing || Tuning;

    /// <summary>The camera of the App view during Play.</summary>
    private Camera PlayCamera => _freeCamera ?? Scene.MainCamera;

    private void BeginTuning(ScenePlayer session, Func<string, Scene> read)
    {
        (_scriptTypes, _scriptFields) = (session.Scripts.Types, session.Scripts.DescribeFields());
        _live = new(new(read, key => ProjectAssets.DescribeMaterial(_assets.ReadMaterial(key))), _scriptFields);
        _authoredScene = _editScene;
        _tunedName = _sceneName;
        _tunedMaterials.Clear();
        _componentCards.Clear();
        ShowRunningScene();
    }

    /// <summary>Gives the panels back to the open scene and returns what the user changed.</summary>
    private PlayChanges? EndTuning()
    {
        var changes = _live?.Changes;
        if (_authoredScene is { } authored) _editScene = authored;
        (_authoredScene, _tuned, _live, _stopPlay) = (null, null, null, false);
        (_freeCamera, _freeFly) = (null, null);
        _componentCards.Clear();
        _transformDrag = null;
        _marquee = null;
        _renaming = null;
        _activeField = null;
        PruneSelection();
        if (_materialDraft is not null && _selectedAsset is { } key)
        {
            // The draft holds the values of the game.
            SelectAsset(null);
            Try(() => SelectAsset(key));
        }
        return changes;
    }

    /// <summary>Follows the game to the scene it plays, before the panels draw.</summary>
    private void UpdatePlayTuning()
    {
        if (_stopPlay && _play is not null) StopPlay();
        AnswerPlayCalls();
        ShowRunningScene();
    }

    private void ShowRunningScene()
    {
        if (_play is not { } play || _authoredScene is not { } authored) return;
        if (!play.IsRunning(_tunedName) && play.Loading.Active is { } active) _tunedName = active;
        if (play.IsRunning(_tunedName))
        {
            var (scene, graphics, runtime) = play.Running(_tunedName);
            _editScene = scene;
            _tuned = (_tunedName, graphics, runtime);
        }
        else (_editScene, _tuned) = (authored, null);
        if (_transformDrag is { } drag && drag.Targets.Any(node => !IsIn(node, _editScene))) _transformDrag = null;
        // The game destroys objects at any time.
        if (_selection.Ids.Count > 0) PruneSelection();
    }

    private static bool IsIn(Node node, Scene scene)
    {
        while (node.Parent is { } parent) node = parent;
        return node == scene.Root;
    }

    /// <summary>Attaches what the last edit needs to draw. A running scene has it already.</summary>
    private void BindEdited()
    {
        if (_play is null) _graphics.Bind(_editScene);
    }

    /// <summary>Runs an edit on the running scene, which <see cref="Mutate"/> hands over during Play.</summary>
    private void Tune(string name, Action edit, IReadOnlyList<Node>? nodes, bool settingsOnly = false)
    {
        if (!Tuning || _tuned is not { } tuned) throw new InvalidOperationException("Wait until the game runs.");
        if (nodes is not null) _live!.Change(tuned.Name, tuned.Runtime, tuned.Graphics, nodes, edit);
        else if (settingsOnly)
        {
            var light = _editScene.LightUiTheme;
            _live!.ChangeSettings(tuned.Name, _editScene, tuned.Graphics, edit);
            if (_editScene.LightUiTheme != light && Scene == _editScene) Gui.Theme = light ? Vultured.Ui.Theme.Dark() : Vultured.Ui.Theme.Light();
        }
        else throw new InvalidOperationException($"Stop Play to {ComponentEditing.InSentence(name)}.");
        Session.Touch(name);
    }

    private void TuneMaterial(string key, JsonObject before, JsonObject material)
    {
        var settings = ProjectAssets.ParseMaterial(material);
        _assets.ValidateMaterial(settings);
        if (!_play!.TuneMaterial(key, settings)) Report($"The game shows this change of {Path.GetFileName(key)} the next time it starts.");
        Session.Touch(Path.GetFileName(key));
        _live!.Changes.Record(key, PlayChanges.MaterialDifferences(before, material));
        _tunedMaterials[key] = material.DeepClone().AsObject();
    }

    /// <summary>Opens the shared material of a mesh in the Asset tab: its values change on everything in the game that uses it.</summary>
    private void DrawTuneMaterial(Node node)
    {
        if (node.Components?.MeshRenderer?.Material is not { } material || !material.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)) return;
        var key = material[MaterialAssets.Prefix.Length..];
        if (EditorWidgets.Action("Edit material")) Try(() =>
        {
            SelectAsset(key);
            _materialDraft = TunedMaterial(key).DeepClone().AsObject();
        });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(key);
    }

    private void FollowDrag(TransformDrag drag)
    {
        if (_tuned is not { } tuned) return;
        Session.Touch($"the place of {drag.Targets[0].Name}");
        LiveEditing.Follow(tuned.Runtime, drag.Targets);
        drag.LiveAfter = [.. drag.Targets.Select(LiveEditing.Save)];
    }

    private void EndLiveDrag(TransformDrag drag)
    {
        if (_tuned is not { } tuned || drag.LiveBefore is not { } before || drag.LiveAfter is not { } after) return;
        for (var index = 0; index < drag.Targets.Length; index++) _live!.RecordDrag(tuned.Name, drag.Targets[index], before[index], after[index], pivot: drag.Pick.Handle == GizmoHandle.Pivot);
    }

    private bool IsTuned(Node node, string path) => _tuned is { } tuned && (_live!.Changes.Changed(tuned.Name, node.Id, path) || IsPinned(node, path));

    private bool IsPinned(Node node, string path) => _tuned is { } tuned && _live!.Changes.Pinned(tuned.Name, node.Id, path);

    private void DrawKeepItem(IReadOnlyList<Node> nodes, string path)
    {
        var pinned = nodes.All(node => IsPinned(node, path));
        var label = path is "name" or "visible" ? $"Keep {(path == "name" ? "name" : "visibility")} after Stop" : "Keep after Stop";
        if (ImGui.MenuItem(EditorWidgets.Label(EditorIcon.Pin, label), "", pinned) && _tuned is { } tuned)
            foreach (var node in nodes) _live!.Changes.Pin(tuned.Name, node.Id, path, !pinned);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip("What you set here during Play goes to the edited scene when Play stops, without asking.");
    }

    private void DrawRunningScenes()
    {
        if (!EditorWidgets.BeginCombo("##scene", EditorWidgets.Label(EditorIcon.Play, _tuned?.Name ?? "Loading…"))) return;
        foreach (var name in _play!.RunningScenes.ToArray())
            if (EditorWidgets.SelectionRow(name, name == _tunedName))
            {
                _tunedName = name;
                ShowRunningScene();
            }
        ImGui.EndCombo();
    }

    private void SetPlayScale(PlayClock clock, float scale)
    {
        if (clock.Time.Scale == scale) return;
        Session.Touch("time scale");
        clock.Time.Scale = scale;
    }

    private void StepFixed()
    {
        if (_tuned is { } tuned) _playClock?.Step(tuned.Runtime.ToFixedStep);
    }

    /// <summary>The free camera, the time scale and the changes so far, beside the title of the App view.</summary>
    private void DrawPlayControls(float width)
    {
        var free = _freeCamera is not null;
        var room = width - ImGui.CalcTextSize("App").X - ImGui.GetStyle().ItemSpacing.X;
        var button = EditorWidgets.RowHeight * Scale + ImGui.GetStyle().ItemSpacing.X;
        if (room < button) return;
        ImGui.SameLine();
        if (free) ImGui.PushStyleColor(ImGuiCol.Text, Accent);
        if (EditorWidgets.IconButton(EditorIcon.Camera, free ? $"Back to the game's camera ({ShortcutLabel(EditorCommand.FreeCamera)})"
            : $"Free camera ({ShortcutLabel(EditorCommand.FreeCamera)}): hold the right button over the App view to look, with W A S D Q E to fly")) ToggleFreeCamera();
        if (free) ImGui.PopStyleColor();
        room -= button;
        var figure = ImGui.CalcTextSize("0.00×").X + 2 * ImGui.GetStyle().ItemSpacing.X;
        if (room < 60 * Scale + figure || _playClock is not { } clock) return;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80 * Scale < room - figure ? 80 * Scale : 60 * Scale);
        var scale = clock.Time.Scale;
        if (ImGui.SliderFloat("##timeScale", ref scale, 0, 2, "") && float.IsFinite(scale)) SetPlayScale(clock, MathF.Max(0, scale));
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) SetPlayScale(clock, 1);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip("Time scale, which scripts have as App.Time.Scale. Right-click for normal speed.");
        ImGui.SameLine();
        ImGui.TextUnformatted(FormattableString.Invariant($"{clock.Time.Scale:0.00}×"));
        room -= 80 * Scale + figure + ImGui.GetStyle().ItemSpacing.X;
        if (_live is not { Changes.Any: true } live) return;
        var changes = live.Changes.List();
        var label = $"Changes ({changes.Count})";
        if (changes.Count == 0 || room < EditorWidgets.ToolbarWidth(EditorIcon.List, label)) return;
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.List, label)) ImGui.OpenPopup("Play changes");
        ImGui.SetNextWindowSizeConstraints(new Vector2(320, 0) * Scale, new Vector2(520, 420) * Scale);
        if (!EditorWidgets.BeginPopup("Play changes")) return;
        ImGui.TextColored(Muted, "Tick what to keep without being asked when Play stops.");
        foreach (var change in changes)
        {
            var pinned = live.Changes.Pinned(change);
            if (DrawChange(change, ref pinned)) live.Changes.Pin(change.Scene, change.Node, change.Path, pinned);
        }
        ImGui.EndPopup();
    }

    /// <summary>A row with a tick box: what changed, the value of the edited scene and the new one.</summary>
    private static bool DrawChange(PlayChange change, ref bool ticked)
    {
        ImGui.PushID(change.Id);
        var text = $"{DisplayName(change.IsMaterial ? Path.GetFileName(change.Scene) : change.Name)}  ·  {change.Label}";
        if (change.Spawned is null) text += $"  {Short(change.Authored)} → {Short(change.Value)}";
        var clicked = EditorWidgets.Toggle(EditorWidgets.FitLabel(text, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemInnerSpacing.X) + "###keep", ref ticked);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip(change.Spawned is not null ? $"{text}\nThe game created it. Keeping it adds it to {change.Scene}." : $"{text}\n{change.Scene}");
        ImGui.PopID();
        return clicked;

        static string Short(JsonNode? value)
        {
            var text = value switch
            {
                null => "default",
                JsonValue single when single.TryGetValue<double>(out var number) => number.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                JsonValue single when single.TryGetValue<string>(out var word) => word,
                _ => value.ToJsonString(),
            };
            return text.Length <= 40 ? text : text[..40] + "…";
        }
    }

    private void ToggleFreeCamera()
    {
        _playInput?.ReleaseCursor();
        if (_freeCamera is not null)
        {
            (_freeCamera, _freeFly) = (null, null);
            return;
        }
        var camera = new Camera { IgnoresParallax = true };
        SceneViewPose.Read(Scene.MainCamera, roll: true).Apply(camera);
        _freeCamera = camera;
        if (Input.Mice.Count == 0 || Input.Keyboards.Count == 0) return;
        _freeFly = new(camera, Input)
        {
            UpKey = Silk.NET.Input.Key.E, DownKey = Silk.NET.Input.Key.Q,
            MouseBlocked = () => !_gameHovered,
            KeyboardBlocked = () => ImGui.GetIO().WantTextInput || _freeFly?.Looking != true,
            // The game keeps the gamepad.
            GamepadBlocked = () => true,
        };
    }

    private void UpdateFreeCamera()
    {
        if (_freeCamera is not { } camera || _freeFly is not { } fly) return;
        var before = (camera.Yaw, camera.Pitch);
        fly.Update(Time.Delta);
        if (before != (camera.Yaw, camera.Pitch)) camera.ViewBasis = null;
    }

    /// <summary>Keeps the pinned changes and asks about the others.</summary>
    private void OfferChanges(PlayChanges? changes)
    {
        if (_refreshAssets)
        {
            _refreshAssets = false;
            RefreshAssetResources();
        }
        if (changes?.List() is not { Count: > 0 } found) return;
        // Changes that cannot be written stay on offer, so nothing is lost.
        _offered = [.. found.Select(change => (change, true))];
        var pinned = found.Where(changes.Pinned).ToArray();
        if (pinned.Length > 0) KeepChanges(pinned);
        _offered.RemoveAll(item => pinned.Contains(item.Change));
        if (_offered.Count == 0) _offered = null;
    }

    private void DrawKeepDialog()
    {
        if (_offered is not { } offered)
        {
            // The command line answered while the question was open.
            if (!ImGui.IsPopupOpen(KeepDialog) || !EditorWidgets.BeginDialog(KeepDialog, 560)) return;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        if (!ImGui.IsPopupOpen(KeepDialog)) ImGui.OpenPopup(KeepDialog);
        if (!EditorWidgets.BeginDialog(KeepDialog, 560)) return;
        ImGui.TextWrapped("You changed these while the game ran. Those you keep become one undo step of the scene. Materials are written to their files.");
        var row = ImGui.GetFrameHeightWithSpacing();
        if (ImGui.BeginChild("##changes", new(0, MathF.Min(offered.Count, 10) * row + 4 * Scale)))
            for (var index = 0; index < offered.Count; index++)
            {
                var keep = offered[index].Keep;
                if (DrawChange(offered[index].Change, ref keep)) offered[index] = offered[index] with { Keep = keep };
            }
        ImGui.EndChild();
        var kept = offered.Where(item => item.Keep).Select(item => item.Change).ToArray();
        if (EditorWidgets.Dialog($"Keep {kept.Length}###keepChanges", EditorTone.Primary, kept.Length > 0))
        {
            ImGui.CloseCurrentPopup();
            Try(() =>
            {
                KeepChanges(kept);
                _offered = null;
            });
        }
        ImGui.SameLine();
        if (EditorWidgets.Dialog("Discard all", EditorTone.Danger))
        {
            _offered = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>Writes changes into the scenes they belong to, one undo step for each scene, and into material files.</summary>
    private void KeepChanges(IReadOnlyCollection<PlayChange> kept)
    {
        foreach (var material in kept.Where(change => change.IsMaterial).GroupBy(change => change.Scene))
        {
            var settings = PlayChanges.ApplyMaterial(ProjectAssets.DescribeMaterial(_assets.ReadMaterial(material.Key)), material);
            using (_project.Lock()) _assets.WriteMaterial(material.Key, ProjectAssets.ParseMaterial(settings), overwrite: true);
            _refreshAssets = true;
        }
        if (_refreshAssets)
        {
            _refreshAssets = false;
            RefreshAssetResources();
            if (_selectedAsset is { } key && _materialDraft is not null)
            {
                SelectAsset(null);
                SelectAsset(key);
            }
        }
        foreach (var group in kept.Where(change => !change.IsMaterial).GroupBy(change => change.Scene, StringComparer.OrdinalIgnoreCase))
        {
            var changes = group.ToArray();
            var name = changes.Length == 1 ? $"Keep {ComponentEditing.InSentence(changes[0].Label)} of {changes[0].Name} from Play" : $"Keep {changes.Length} changes from Play";
            if (group.Key.Equals(_sceneName, StringComparison.OrdinalIgnoreCase))
            {
                Mutate(name, () => Restore(PlayChanges.Apply(SceneSerializer.Save(_editScene), changes, _project.Prefabs.Relink)));
                continue;
            }
            var document = _openScenes.TryGetValue(group.Key, out var open) ? open : ReadDocument(group.Key);
            var before = SceneEditState.Capture(document.Scene);
            var scene = Workspace.Decode(PlayChanges.Apply(SceneSerializer.Save(document.Scene), changes, _project.Prefabs.Relink));
            document.History.EndGesture();
            document.History.Record(name, before, SceneEditState.Capture(scene), name);
            _openScenes[group.Key] = document with { Scene = scene };
            RefreshOverlays();
        }
        Report(kept.Count == 1 ? "Kept 1 change from Play" : $"Kept {kept.Count} changes from Play");
    }
}
