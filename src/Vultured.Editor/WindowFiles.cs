namespace Vultured.Editor;

/// <summary>The files that the document windows write by themselves, when the editor closes before they could.</summary>
internal sealed partial class EditorApp
{
    /// <summary>Writes what is typed or changed in the document windows and not in its file yet. What fails is reported and stays unsaved.</summary>
    private void SaveWindowFiles()
    {
        Try(_textField.Commit);
        Try(CommitStringCell);
        Try(SaveWaitingCells);
        Try(() => _dialogue?.Sync(held: false));
        Try(SaveAnimator);
        Try(SaveLogic);
        Try(SaveRig);
        Try(SaveMixer);
    }

    private IEnumerable<string> UnsavedWindowFiles()
    {
        foreach (var table in _waitingCells.Select(cell => cell.Table).Distinct()) yield return $"Texts of {table} could not be saved.";
        if (_dialogue is { Unsaved: true } dialogue) yield return $"The dialogue {dialogue.Key} could not be saved.";
        if (_animatorUnsaved) yield return $"The animator controller {_animatorKey} could not be saved.";
        if (_logic is { Unsaved: true } graph) yield return $"The logic graph {graph.Key} could not be saved.";
        if (_rigUnsaved) yield return $"The sprite rig {_rigKey} could not be saved.";
        if (_mixerUnsaved) yield return "The audio mixer of the project could not be saved.";
    }
}
