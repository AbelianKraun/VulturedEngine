namespace Vultured.Editor;

internal sealed class EditHistory
{
    public const int DefaultStepLimit = 200;
    public const long DefaultByteBudget = 32 * 1024 * 1024;

    internal sealed record Step(string Name, Dictionary<SceneEditKey, JsonEdit> Changes)
    {
        public long Bytes { get; } = 144 + 2L * Name.Length
            + Changes.Sum(change => 96 + 2L * (change.Key.Setting?.Length ?? 0) + change.Value.Bytes);
    }

    private readonly List<Step> _steps = [];
    private readonly HashSet<SceneEditKey> _dirty = [];
    private SceneEditState _saved;
    private string? _mergeKey;
    private bool _oversizedGesture;

    public EditHistory(Scene scene, int stepLimit = DefaultStepLimit, long byteBudget = DefaultByteBudget)
    {
        StepLimit = Math.Max(1, stepLimit);
        ByteBudget = Math.Max(1, byteBudget);
        _saved = SceneEditState.Capture(scene);
    }

    public IReadOnlyList<Step> Steps => _steps;
    public int StepLimit { get; private set; }
    public long ByteBudget { get; private set; }
    public int Position { get; private set; }
    public long Bytes { get; private set; }
    public bool Trimmed { get; private set; }
    public bool CanUndo => Position > 0;
    public bool CanRedo => Position < _steps.Count;
    /// <summary>Whether the scene differs from what was last loaded or saved.</summary>
    public bool HasEdits => _dirty.Count != 0;
    /// <summary>Whether the file of the scene is gone, which leaves only the scene in memory.</summary>
    public bool FileMissing
    {
        get;
        set
        {
            // What the disk held at this version is not there any more.
            if (value && !field) Version++;
            field = value;
        }
    }
    public bool IsDirty => FileMissing || HasEdits;

    /// <summary>Grows with every change to the scene, each step of a merged gesture included, and when its file goes missing.</summary>
    public long Version { get; private set; }

    /// <summary>Counts edits, undos and redos; a merged gesture counts once.</summary>
    public long Edits { get; private set; }

    public bool Record(string name, SceneEditState before, SceneEditState after, string? mergeKey = null)
    {
        var keys = before.Keys.Union(after.Keys)
            .Where(key => before.GetValueOrDefault(key) != after.GetValueOrDefault(key)).ToArray();
        if (keys.Length == 0) return false;
        var merge = mergeKey is not null && mergeKey == _mergeKey && Position == _steps.Count;
        Version++;
        if (!merge) Edits++;
        if (merge && _oversizedGesture)
        {
            foreach (var key in keys) UpdateDirty(key, after.GetValueOrDefault(key));
            return true;
        }

        var previous = merge && CanUndo ? _steps[Position - 1] : null;
        var changes = previous is null ? [] : new Dictionary<SceneEditKey, JsonEdit>(previous.Changes);
        foreach (var key in keys)
        {
            var original = before.GetValueOrDefault(key);
            if (previous?.Changes.TryGetValue(key, out var earlier) == true)
                original = earlier.Apply(original, redo: false);
            if (JsonEdit.Between(original, after.GetValueOrDefault(key)) is { } edit) changes[key] = edit;
            else changes.Remove(key);
        }

        foreach (var key in keys) UpdateDirty(key, after.GetValueOrDefault(key));
        if (previous is not null) Position--;
        DiscardAfterPosition();
        if (changes.Count != 0)
        {
            var step = new Step(name, changes);
            _steps.Add(step);
            Bytes += step.Bytes;
            Position++;
        }
        _mergeKey = changes.Count == 0 ? null : mergeKey;
        _oversizedGesture = changes.Count != 0 && _steps[^1].Bytes > ByteBudget;
        Trim();
        return true;
    }

    public void SetLimits(int stepLimit, long byteBudget)
    {
        EndGesture();
        StepLimit = Math.Max(1, stepLimit);
        ByteBudget = Math.Max(1, byteBudget);
        Trim();
    }

    /// <param name="sculpt">Gives an edit layer of the terrain, or its base for an empty id, other sculpted heights. With it, going over strokes that moved nothing but the
    /// ground costs what they touched and not the size of the scene.</param>
    public void Jump(int position, Scene scene, Action<string> restore, Action<Guid, TerrainSculpt?>? sculpt = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, _steps.Count);
        EndGesture();
        if (position == Position) return;
        var keys = _steps.Take(Math.Min(position, Position)..Math.Max(position, Position)).SelectMany(step => step.Changes.Keys).ToHashSet();
        var ground = sculpt is not null && scene.Landscape is not null && keys.All(SceneEditState.IsSculpt);
        var tiles = keys.Where(SceneEditState.IsSculpt).ToLookup(key => key.Node, key => key.Tile);
        var state = ground ? new SceneEditState() : SceneEditState.Capture(scene);
        if (ground)
            foreach (var layer in tiles) state.AddSculpt(scene.Landscape!.SculptOf(layer.Key), layer.OfType<int>(), layer.Key);
        for (var index = Position; index < position; index++)
            Apply(_steps[index], redo: true);
        for (var index = Position - 1; index >= position; index--)
            Apply(_steps[index], redo: false);
        if (ground)
            foreach (var layer in tiles) sculpt!(layer.Key, state.Sculpt(scene.Landscape!.SculptOf(layer.Key), layer.OfType<int>(), layer.Key));
        else restore(state.ToSceneJson());
        Position = position;
        Version++;
        Edits++;
        if (ground)
            foreach (var key in keys) UpdateDirty(key, state.GetValueOrDefault(key));
        else UpdateDirty(state);

        void Apply(Step step, bool redo)
        {
            foreach (var (key, edit) in step.Changes)
                if (edit.Apply(state.GetValueOrDefault(key), redo) is { } value) state[key] = value;
                else state.Remove(key);
        }
    }

    /// <summary>Takes back the gesture recorded last, as if it had not happened: it leaves nothing to redo.</summary>
    public void CancelGesture(Scene scene, Action<string> restore)
    {
        if (_mergeKey is null || Position == 0 || Position != _steps.Count) return;
        Jump(Position - 1, scene, restore);
        DiscardAfterPosition();
    }

    public void EndGesture() => (_mergeKey, _oversizedGesture) = (null, false);

    public void MarkSaved(Scene scene)
    {
        EndGesture();
        _saved = SceneEditState.Capture(scene);
        FileMissing = false;
        _dirty.Clear();
    }

    private void UpdateDirty(SceneEditState state)
    {
        _dirty.Clear();
        foreach (var key in _saved.Keys.Union(state.Keys)) UpdateDirty(key, state.GetValueOrDefault(key));
    }

    private void UpdateDirty(SceneEditKey key, string? value)
    {
        if (_saved.GetValueOrDefault(key) == value) _dirty.Remove(key);
        else _dirty.Add(key);
    }

    private void DiscardAfterPosition()
    {
        for (var index = Position; index < _steps.Count; index++) Bytes -= _steps[index].Bytes;
        _steps.RemoveRange(Position, _steps.Count - Position);
    }

    private void Trim()
    {
        while (_steps.Count > StepLimit || Bytes > ByteBudget)
        {
            // Drop old applied edits first, then the end of the redo branch.
            var index = Position > 0 ? 0 : _steps.Count - 1;
            Bytes -= _steps[index].Bytes;
            _steps.RemoveAt(index);
            if (Position == 0) continue;
            Position--;
            Trimmed = true;
        }
    }
}
