using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string RecoveryDialog = "Recovery copies";
    // Null in automated runs (--frames), which neither write copies nor stop on the dialog.
    private SceneRecovery? _recovery;
    private SceneAutosave? _autosave;
    private double _nextAutosave;
    private bool _cleanClose;
    private bool _showRecovery;
    private IReadOnlyList<RecoveryCopy> _recoveryCopies = [];
    private readonly Dictionary<string, string> _recoveryChanges = [];
    private bool _autosaveEnabled;
    private int _autosaveSeconds;
    private int _autosaveEdits;
    private string _recoveryFolder = "";

    private void OpenRecovery()
    {
        if (_automated) return;
        string folder;
        try { folder = SceneRecovery.ResolveFolder(_project, _preferences.RecoveryFolder); }
        catch (ArgumentException error)
        {
            Report($"Recovery folder: {error.Message}", error: true);
            folder = SceneRecovery.ResolveFolder(_project, "");
        }
        CloseRecovery(clean: true);
        _recovery = new SceneRecovery(_project, folder);
        _autosave = new SceneAutosave(_recovery, _preferences);
    }

    private void CloseRecovery(bool clean)
    {
        if (clean) Try(() => _recovery?.Close());
        _recovery?.Dispose();
        (_recovery, _autosave) = (null, null);
    }

    /// <summary>Asks about copies a crashed editor left behind. Copies that cannot be read only reach the console.</summary>
    private void OfferRecovery() => Try(() =>
    {
        RefreshRecovery();
        foreach (var copy in _recoveryCopies)
            if (copy.Error is not null) Log.Warning($"Ignored unreadable recovery copy {copy.Id}: {copy.Error}");
        _showRecovery = _recoveryCopies.Any(copy => copy.Offered);
    });

    private void RefreshRecovery()
    {
        _recoveryChanges.Clear();
        _recoveryCopies = _recovery?.List().Where(copy => !copy.Live).ToArray() ?? [];
    }

    private List<AutosaveDocument> UnsavedDocuments()
    {
        var documents = new List<AutosaveDocument>(_openScenes.Count + 1) { new(_sceneName, Authored, _revision, _history) };
        foreach (var (name, document) in _openScenes) documents.Add(new(name, document.Scene, document.Revision, document.History));
        return documents;
    }

    private void UpdateAutosave(bool force = false)
    {
        if (_autosave is null || !force && (Time.Total < _nextAutosave || ImGui.IsMouseDown(ImGuiMouseButton.Left))) return;
        _nextAutosave = Time.Total + .5;
        Try(() => _autosave.Update(Time.Total, Editing, UnsavedDocuments(), force));
    }

    /// <summary>Restores into the open scene as one undoable, unsaved edit. The scene file changes only when the user saves.</summary>
    private void RestoreRecovery(RecoveryCopy copy)
    {
        if (UnsavedPrefabs(copy.Scene) is { Length: > 0 } unsaved)
            throw new InvalidOperationException($"Save or undo the changes to {string.Join(", ", unsaved.Select(DocumentTitle))} first.");
        if (copy.FileSavedAt is null)
        {
            _recovery!.Restore(copy);
            RefreshLists();
            Show();
        }
        else
        {
            var json = SceneSerializer.Save(_recovery!.ReadScene(copy));
            Show();
            Mutate("Restore recovery copy", () => Restore(json));
            _autosave!.Adopt(copy, new(_sceneName, _editScene, _revision, _history), Time.Total);
        }
        Report($"Restored unsaved changes to {copy.Scene}");

        void Show()
        {
            if (ProjectAssets.IsPrefab(copy.Scene)) OpenPrefab(copy.Scene);
            else GoToScene(copy.Scene);
        }
    }

    private void DrawRecovery()
    {
        if (_showRecovery && Editing)
        {
            ImGui.OpenPopup(RecoveryDialog);
            _showRecovery = false;
        }
        if (!EditorWidgets.BeginDialog(RecoveryDialog, 560)) return;
        EditorWidgets.WrappedText(_recoveryCopies.Count == 0 ? "No recovery copies." :
            "The editor closed before these changes were saved. Restoring opens them as unsaved changes, and the scene file stays as it is until you save.");
        Action? chosen = null;
        foreach (var copy in _recoveryCopies)
        {
            ImGui.PushID(copy.Id);
            ImGui.Separator();
            ImGui.PushFont(EditorFonts.Semibold);
            ImGui.TextUnformatted(copy.Scene);
            ImGui.PopFont();
            ImGui.TextUnformatted($"Copy: {copy.SavedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}   Scene file: "
                + (copy.FileSavedAt is { } saved ? $"{saved.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "missing"));
            if (copy.Error is not null) EditorWidgets.ErrorText($"Unreadable: {copy.Error}");
            else if (!copy.Newer) EditorWidgets.EmptyState("Older than the scene file.");
            else if (copy.FileChanged) EditorWidgets.EmptyState("The scene file changed after these edits began.");
            if (EditorWidgets.Dialog("Restore", EditorTone.Primary, Editing && copy.Error is null)) chosen = () => RestoreRecovery(copy);
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Show changes", enabled: copy.Error is null))
                Try(() => _recoveryChanges[copy.Id] = _recovery!.Compare(copy).ToString());
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Discard", EditorTone.Danger)) chosen = () => _recovery!.Discard(copy);
            if (_recoveryChanges.TryGetValue(copy.Id, out var changes)) EditorWidgets.WrappedText(changes);
            ImGui.PopID();
        }
        if (chosen is not null)
        {
            Try(chosen);
            Try(RefreshRecovery);
            if (_recoveryCopies.All(copy => copy.Error is not null)) ImGui.CloseCurrentPopup();
        }
        ImGui.Separator();
        if (EditorWidgets.Dialog(_recoveryCopies.Count == 0 ? "Close" : "Decide later")) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void LoadAutosavePreferences() => (_autosaveEnabled, _autosaveSeconds, _autosaveEdits, _recoveryFolder) =
        (_preferences.Autosave, _preferences.AutosaveSeconds, _preferences.AutosaveEdits, _preferences.RecoveryFolder);

    private void DrawAutosavePreferences()
    {
        EditorWidgets.Section(EditorIcon.Save, "Autosave");
        EditorWidgets.CheckProperty("Keep recovery copies", ref _autosaveEnabled);
        EditorWidgets.InputInt("Interval (seconds)", ref _autosaveSeconds);
        EditorWidgets.InputInt("Or after edits", ref _autosaveEdits);
        EditorWidgets.InputText("Folder for copies", ref _recoveryFolder, 512);
        if (string.IsNullOrWhiteSpace(_recoveryFolder)) EditorWidgets.EmptyState("Copies go to Library/Recovery in the project.");
        var valid = _autosaveSeconds is >= EditorPreferences.MinimumAutosaveSeconds and <= EditorPreferences.MaximumAutosaveSeconds
            && _autosaveEdits > 0;
        if (!valid) EditorWidgets.ErrorText($"Use {EditorPreferences.MinimumAutosaveSeconds} to {EditorPreferences.MaximumAutosaveSeconds} seconds and at least 1 edit.");
        var changed = _autosaveEnabled != _preferences.Autosave || _autosaveSeconds != _preferences.AutosaveSeconds
            || _autosaveEdits != _preferences.AutosaveEdits || _recoveryFolder.Trim() != _preferences.RecoveryFolder;
        if (!EditorWidgets.Toolbar(EditorIcon.Check, "Apply autosave", enabled: Editing && valid && changed)) return;
        Try(() =>
        {
            Directory.CreateDirectory(SceneRecovery.ResolveFolder(_project, _recoveryFolder));
            var moved = _recoveryFolder.Trim() != _preferences.RecoveryFolder;
            _preferences.Autosave = _autosaveEnabled;
            _preferences.AutosaveSeconds = _autosaveSeconds;
            _preferences.AutosaveEdits = _autosaveEdits;
            _preferences.RecoveryFolder = _recoveryFolder.Trim();
            SaveEditorSettings();
            if (!moved) return;
            OpenRecovery();
            UpdateAutosave(force: true);
        });
    }
}
