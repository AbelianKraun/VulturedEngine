using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// Text fields that store what was typed once they are left, for names other settings refer to. What is typed stays with the thing
/// the field was drawn for, also when a click selects another one and the field is not drawn any more.
/// </summary>
internal sealed class TextDraft
{
    private uint _id;
    private string _before = "", _text = "";
    private Action<string>? _store;
    private int _frame;
    private bool _left;

    /// <summary>
    /// Draws a field. <paramref name="store"/> gets the text from <see cref="Update"/> or <see cref="Commit"/>, so it must name what it
    /// changes and not read the selection. The ID stack tells the fields of different things apart.
    /// </summary>
    public void Field(string label, string value, Action<string> store)
    {
        var id = ImGui.GetID(label);
        var mine = _store is not null && _id == id;
        var text = mine ? _text : value;
        EditorWidgets.InputText(label, ref text, 128);
        if (ImGui.IsItemActive())
        {
            if (!mine)
            {
                Commit();
                (_id, _before, _left) = (id, value, false);
            }
            (_text, _store, _frame) = (text, store, ImGui.GetFrameCount());
        }
        // Escape puts the old text back, and then there is nothing to store.
        else if (mine && !_left) (_text, _left) = (text, true);
    }

    /// <summary>Stores the text of a field that was left or is gone. Runs once in every frame, before the fields.</summary>
    public void Update()
    {
        if (_store is not null && (_left || _frame < ImGui.GetFrameCount() - 1)) Commit();
    }

    /// <summary>Stores what is typed at once, as before another file opens.</summary>
    public void Commit()
    {
        if (_store is not { } store) return;
        _store = null;
        if (_text != _before) store(_text);
    }

    /// <summary>Why a typed name cannot be taken, or null when it can.</summary>
    /// <param name="what">What it names, such as "blend space".</param>
    public static string? Refusal(string what, string name, IEnumerable<string> taken) => string.IsNullOrWhiteSpace(name) ? $"The {what} needs a name."
        : taken.Contains(name) ? $"There is already a {what} '{name}'." : null;
}
