using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

/// <summary>
/// The open dialogue of the Dialogue window. A change is written to the file as soon as the pointer and the keyboard let
/// go of it, and the file is read again when something else writes it.
/// </summary>
internal sealed class DialogueDocument
{
    private const int MostSteps = 200;
    private readonly ProjectAssets _assets;
    private readonly List<string> _undo = [], _redo = [];
    private readonly OpenFile _file;
    private bool _gesture;

    public DialogueDocument(ProjectAssets assets, string key)
    {
        (_assets, Key, _file) = (assets, key, new(assets.TextureFile(key)));
        Show(Read());
    }

    public string Key { get; }
    /// <summary>Whether a change is not in the file yet.</summary>
    public bool Unsaved { get; private set; }
    public string Text { get; private set; }
    public DialogueAsset Dialogue { get; private set; }
    /// <summary>What is wrong, by line. The first <see cref="Unread"/> are lines the graph cannot show.</summary>
    public IReadOnlyList<DialogueProblem> Problems { get; private set; }
    /// <summary>The first line that could not be read, which a change in the graph would lose, or 0.</summary>
    public int Unread { get; private set; }
    /// <summary>Why the file as it is now cannot be read, or null. Until it can, the text stays as it is and is not written.</summary>
    public string? Error => _file.Error;
    /// <summary>Whether the graph can change: a change would lose what it cannot show.</summary>
    public bool Editable => Unread == 0 && Error is null;
    public bool CanUndo => Error is null && _undo.Count > 0;
    public bool CanRedo => Error is null && _redo.Count > 0;

    /// <summary>Takes a new text. While <paramref name="held"/>, such as during typing, all changes are one step to undo.</summary>
    public void Set(string text, bool held = false)
    {
        if (text == Text || Error is not null) return;
        if (!_gesture)
        {
            _undo.Add(Text);
            if (_undo.Count > MostSteps) _undo.RemoveAt(0);
        }
        _gesture = held;
        _redo.Clear();
        Show(text);
        Unsaved = true;
    }

    public void Set(DialogueAsset dialogue, bool held = false) => Set(dialogue.ToText(), held);

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    private void Step(List<string> from, List<string> to)
    {
        if (from.Count == 0 || Error is not null) return;
        to.Add(Text);
        Show(from[^1]);
        from.RemoveAt(from.Count - 1);
        Unsaved = true;
        _gesture = false;
    }

    [MemberNotNull(nameof(Text), nameof(Dialogue), nameof(Problems))]
    private void Show(string text)
    {
        Text = text;
        Dialogue = DialogueAsset.Read(text, Dialogues.NameOf(Key), out var unread);
        Unread = unread.Count > 0 ? unread[0].Line : 0;
        Problems = [.. unread.Concat(Dialogue.Check()).OrderBy(problem => problem.Line)];
    }

    /// <summary>Whether the last <see cref="Sync"/> put the version of another program over an edit, which is a step to undo now.</summary>
    public bool Overtaken { get; private set; }

    /// <summary>Writes a finished change, or reads a file that changed outside. Returns whether it wrote.</summary>
    public bool Sync(bool held)
    {
        Overtaken = false;
        if (held) return false;
        _gesture = false;
        if (Unsaved && !_file.Changed)
        {
            // When the file is held, the change waits for the next call.
            _assets.WriteDialogue(Key, Text, overwrite: true);
            Unsaved = false;
            _file.Written();
            return true;
        }
        var text = _file.Read(Text, Read)!;
        if (Error is not null) return false;
        (Overtaken, Unsaved) = (Unsaved && text != Text, false);
        if (text == Text) return false;
        if (Text.Length > 0) _undo.Add(Text);
        _redo.Clear();
        Show(text);
        return false;
    }

    private string Read() => _assets.ReadDialogueText(Key).ReplaceLineEndings("\n");
}

/// <summary>The Dialogue window: a conversation as a graph or as text, with the line being said lit up during Play.</summary>
internal sealed partial class EditorApp
{
    private const string DialogueWindow = "Dialogue";
    private bool _dialogueOpen, _focusDialogue, _dialogueFocused, _dialogueAsText;
    private DialogueDocument? _dialogue;
    private int _dialogueNode;
    private int _dialogueLine;
    private double _nextDialogueSync;
    private readonly NodeCanvas _dialogueCanvas = new() { FrameNext = false };
    /// <summary>The chosen node comes into the corner of the view at the next frame.</summary>
    private bool _showDialogueNode;
    private (int Node, Vector2 Offset)? _dialogueMove;
    private (int Node, int Step)? _dialogueLink;
    /// <summary>The node of the talk that the graph was last scrolled to.</summary>
    private string? _dialogueSaid;
    /// <summary>What the graph draws of a dialogue, worked out when the dialogue or the size of the text changes. Labels are cut to fit when they are first seen.</summary>
    private sealed record DialogueDrawing(DialogueAsset Dialogue, float FontSize, Vector2[] Places, Dictionary<string, int> Index, bool[] Wrong, string?[] Names, string?[][] Labels);
    private DialogueDrawing? _dialogueDrawing;

    /// <summary>Opens the window on a dialogue, at the node with <paramref name="line"/> of the file.</summary>
    private void OpenDialogue(string key, int line = 0)
    {
        if (_dialogue?.Key != key)
        {
            _textField.Commit();
            // What was typed last in the other one is not written yet.
            if (_dialogue is not null && _assets.Has(_dialogue.Key) && _dialogue.Sync(held: false)) _scanProject = true;
            if (_dialogue is { Unsaved: true } or { Overtaken: true }) throw OpenFile.Conflict(_dialogue.Key);
            _dialogue = new(_assets, key);
        }
        _dialogueOpen = _focusDialogue = true;
        _dialogueLine = line;
        var nodes = _dialogue.Dialogue.Nodes;
        _dialogueNode = 0;
        for (var index = 0; index < nodes.Count; index++)
            if (nodes[index].Line <= line) _dialogueNode = index;
        _dialogueAsText = _dialogue.Unread > 0;
        ShowDialogueNode();
    }

    private void ShowDialogueNode() => _showDialogueNode = true;

    private void DrawDialogue()
    {
        var held = ImGui.IsAnyItemActive();
        if (_dialogue is not null) Try(() =>
        {
            if (!_assetFiles.Contains(_dialogue.Key)) _dialogue = null;
            else if (Time.UnscaledTotal >= _nextDialogueSync)
            {
                // A file that something else holds is tried again, but not at every frame.
                _nextDialogueSync = Time.UnscaledTotal + 1;
                if (_dialogue.Sync(held)) _scanProject = true;
                if (_dialogue.Overtaken) Report(OpenFile.Overtaken(_dialogue.Key), error: true);
                _nextDialogueSync = 0;
            }
        });
        _dialogueFocused = false;
        if (!_dialogueOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(900, 420) * Scale, ImGuiCond.FirstUseEver);
        if (_focusDialogue) ImGui.SetNextWindowFocus();
        _focusDialogue = false;
        if (EditorWidgets.BeginPanel(DialogueWindow, ref _dialogueOpen))
        {
            _dialogueFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows);
            var talk = _play?.Conversation;
            if (_dialogue is null && talk is not null && _assetFiles.Contains(talk.Asset.Name + DialogueAsset.Extension)) Try(() => OpenDialogue(talk.Asset.Name + DialogueAsset.Extension));
            DrawDialogueToolbar();
            if (_dialogue is not { } document) EditorWidgets.EmptyState("Choose a dialogue, or create one in the Assets panel.");
            else
            {
                if (document.Error is { } error) EditorWidgets.ErrorText($"{document.Key} cannot be read. {error}");
                if (document.Unread > 0) EditorWidgets.ErrorText($"Line {document.Unread} cannot be read. Correct it in Text to change the graph.");
                if (_dialogueAsText) DrawDialogueText(document);
                else
                {
                    var room = ImGui.GetContentRegionAvail();
                    var side = room.X > 560 * Scale;
                    ImGui.BeginChild("##graph", side ? new Vector2(room.X - 320 * Scale, 0) : new Vector2(0, room.Y * 0.55f), ImGuiChildFlags.None,
                        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
                    DrawDialogueGraph(document, talk?.Asset.Name == document.Dialogue.Name ? talk : null);
                    ImGui.EndChild();
                    if (side) ImGui.SameLine();
                    ImGui.BeginChild("##step");
                    ImGui.BeginDisabled(!document.Editable);
                    DrawDialogueDetails(document);
                    ImGui.EndDisabled();
                    ImGui.EndChild();
                }
            }
        }
        EditorWidgets.EndPanel();
    }

    private void DrawDialogueToolbar()
    {
        ImGui.SetNextItemWidth(240 * Scale);
        if (ImGui.BeginCombo("##dialogue", _dialogue?.Key ?? "Choose a dialogue"))
        {
            foreach (var key in _assetFiles.Where(ProjectAssets.IsDialogue))
                if (EditorWidgets.SelectionRow(key, key == _dialogue?.Key)) Try(() => OpenDialogue(key));
            ImGui.EndCombo();
        }
        if (_dialogue is not { } document) return;
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.FileCode, _dialogueAsText ? "Graph" : "Text")) _dialogueAsText = !_dialogueAsText;
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Undo2, $"Undo ({ShortcutLabel(EditorCommand.Undo)} in this window)", document.CanUndo)) document.Undo();
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, $"Redo ({ShortcutLabel(EditorCommand.Redo)} in this window)", document.CanRedo)) document.Redo();
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add node", enabled: document.Editable))
        {
            document.Set(DialogueEditing.AddNode(document.Dialogue, out _, new Vector2(60, 60) - _dialogueCanvas.Scroll));
            _dialogueNode = document.Dialogue.Nodes.Count - 1;
        }
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.LayoutGrid, "Arrange", enabled: document.Editable))
        {
            document.Set(DialogueEditing.Arrange(document.Dialogue));
            ShowDialogueNode();
        }
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Link, "Write keys", enabled: document.Editable)) document.Set(document.Dialogue.WithKeys());
        ImGui.SetItemTooltip("Writes the translation key of every text into the file, so moving a line keeps its translations.");
        var errors = document.Problems.Count(problem => problem.Level == LogLevel.Error);
        if (errors == 0) return;
        ImGui.SameLine();
        EditorWidgets.ColoredText(EditorPalette.Red, errors == 1 ? "1 error" : $"{errors} errors");
    }

    private void DrawDialogueText(DialogueDocument document)
    {
        var text = document.Text;
        var room = ImGui.GetContentRegionAvail();
        var list = MathF.Min(document.Problems.Count, 4) * ImGui.GetTextLineHeightWithSpacing();
        ImGui.PushFont(EditorFonts.Mono);
        if (ImGui.InputTextMultiline("##text", ref text, 1 << 20, room with { Y = room.Y - list - 4 * Scale }, document.Error is null ? ImGuiInputTextFlags.AllowTabInput : ImGuiInputTextFlags.ReadOnly)) document.Set(text, held: true);
        ImGui.PopFont();
        DrawDialogueProblems(document, 0, int.MaxValue);
    }

    private static void DrawDialogueProblems(DialogueDocument document, int from, int to)
    {
        foreach (var problem in document.Problems.Where(problem => problem.Line >= from && problem.Line < to))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, problem.Level switch { LogLevel.Error => EditorPalette.Red, LogLevel.Warning => EditorPalette.Warning, _ => EditorPalette.Muted });
            EditorWidgets.WrappedText(problem.ToString());
            ImGui.PopStyleColor();
        }
    }

    private void DrawDialogueGraph(DialogueDocument document, Conversation? talk)
    {
        var dialogue = document.Dialogue;
        var (canvas, font, unit) = (_dialogueCanvas, ImGui.GetFont(), 0f);
        var drawing = DrawingOf(document);
        Vector2[] places = [.. drawing.Places];
        canvas.Begin(Palette, places);
        var hovered = canvas.Hovered;
        var pressed = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (_showDialogueNode && _dialogueNode < places.Length) canvas.Scroll = Vector2.Min(Vector2.Zero, new Vector2(60, 40) - places[_dialogueNode]);
        _showDialogueNode = false;
        if (_dialogueMove is { } dragged && dragged.Node < places.Length) places[dragged.Node] = canvas.Pointer - dragged.Offset;
        var index = drawing.Index;
        var editable = document.Editable;
        if (talk?.NodeName != _dialogueSaid)
        {
            _dialogueSaid = talk?.NodeName;
            if (_dialogueSaid is not null && index.TryGetValue(_dialogueSaid, out var said))
                canvas.Scroll = DialogueEditing.IntoView(canvas.Scroll, canvas.View, places[said], new(DialogueEditing.NodeWidth, DialogueEditing.HeightOf(dialogue.Nodes[said])));
        }

        // The last node drawn is on top, so it gets the pointer first.
        int? over = null;
        for (var i = places.Length - 1; i >= 0 && over is null && hovered; i--)
        {
            var at = canvas.Pointer - places[i];
            if (at.X >= 0 && at.X < DialogueEditing.NodeWidth + 6 && at.Y >= 0 && at.Y < DialogueEditing.HeightOf(dialogue.Nodes[i])) over = i;
        }
        var draw = canvas.BeginDraw();
        unit = canvas.Unit;
        for (var i = 0; i < places.Length; i++) DrawLinks(i);
        for (var i = 0; i < places.Length; i++)
            if (DialogueEditing.InView(canvas.Scroll, canvas.View, places[i] - new Vector2(8), places[i] + new Vector2(DialogueEditing.NodeWidth, DialogueEditing.HeightOf(dialogue.Nodes[i])) + new Vector2(8))) DrawNode(i);

        if (pressed && over is { } hit)
        {
            _dialogueNode = hit;
            var steps = dialogue.Nodes[hit].Steps;
            var row = (int)MathF.Floor((canvas.Pointer.Y - places[hit].Y - DialogueEditing.HeaderHeight - DialogueEditing.NodePadding) / DialogueEditing.RowHeight);
            var linked = row >= 0 && row < steps.Count && steps[row] is DialogueChoice or DialogueJump;
            if (!editable) { }
            else if (linked && canvas.Pointer.X > places[hit].X + DialogueEditing.NodeWidth - 16) _dialogueLink = (hit, row);
            else _dialogueMove = (hit, canvas.Pointer - places[hit]);
        }
        else if (hovered && (pressed || ImGui.IsMouseClicked(ImGuiMouseButton.Middle) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))) canvas.StartPan();
        canvas.Pan();
        if (_dialogueLink is { } link)
        {
            var pointer = canvas.OnScreen(canvas.Pointer);
            draw.AddBezierCubic(Port(link.Node, link.Step), Port(link.Node, link.Step) + new Vector2(50 * unit, 0), pointer - new Vector2(50 * unit, 0), pointer, ImGui.GetColorU32(Accent), 2 * unit);
            if (over is { } goal) draw.AddRect(canvas.OnScreen(places[goal]), canvas.OnScreen(places[goal]) + new Vector2(DialogueEditing.NodeWidth, DialogueEditing.HeightOf(dialogue.Nodes[goal])) * unit, ImGui.GetColorU32(Accent), 4 * unit, ImDrawFlags.None, 2 * unit);
        }
        draw.PopClipRect();
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        if (_dialogueMove is { } moved && moved.Node < places.Length && Vector2.Distance(places[moved.Node], DialogueEditing.Places(dialogue)[moved.Node]) > 1)
            document.Set(DialogueEditing.Move(dialogue, moved.Node, places[moved.Node]));
        if (_dialogueLink is { } made && made.Node < places.Length && hovered)
        {
            // Dropped on nothing, it makes the node it leads to.
            var changed = dialogue;
            var target = over is { } found ? dialogue.Nodes[found].Name : null;
            if (target is null) changed = DialogueEditing.AddNode(dialogue, out target, canvas.Pointer);
            if (over != made.Node || DialogueAsset.Links(dialogue.Nodes[made.Node]).All(each => each.Step != dialogue.Nodes[made.Node].Steps[made.Step]))
                document.Set(DialogueEditing.Link(changed, made.Node, made.Step, target));
        }
        (_dialogueMove, _dialogueLink) = (null, null);

        Vector2 PortAt(int node, int step) => places[node] + new Vector2(DialogueEditing.NodeWidth, DialogueEditing.HeaderHeight + DialogueEditing.NodePadding + (step + 0.5f) * DialogueEditing.RowHeight);

        Vector2 Port(int node, int step) => canvas.OnScreen(PortAt(node, step));

        bool Said(int node, DialogueStep step) => talk is not null && talk.NodeName == dialogue.Nodes[node].Name
            && (talk.State == ConversationState.Choosing ? talk.Choices.Any(choice => choice.Source.Line == step.Line) : talk.Line?.Source.Line == step.Line);

        void DrawLinks(int node)
        {
            var steps = dialogue.Nodes[node].Steps;
            for (var row = 0; row < steps.Count; row++)
            {
                var target = steps[row] switch { DialogueChoice choice => choice.Target, DialogueJump jump => jump.Target, _ => null };
                if (target is null || target == DialogueAsset.End) continue;
                var (start, end) = (PortAt(node, row), index.TryGetValue(target, out var to) ? places[to] + new Vector2(0, DialogueEditing.HeaderHeight / 2) : PortAt(node, row) + new Vector2(200, 0));
                var reach = new Vector2(MathF.Max(40, MathF.Abs(end.X - start.X) / 2), 8);
                if (!DialogueEditing.InView(canvas.Scroll, canvas.View, Vector2.Min(start, end) - reach, Vector2.Max(start, end) + reach)) continue;
                var from = Port(node, row);
                if (!index.ContainsKey(target))
                {
                    var far = from + new Vector2(26 * unit, 0);
                    draw.AddLine(from, far, ImGui.GetColorU32(EditorPalette.Red), 2 * unit);
                    draw.AddText(font, canvas.FontSize, far + new Vector2(4 * unit, -canvas.FontSize / 2), ImGui.GetColorU32(EditorPalette.Red), $"{target}?");
                    continue;
                }
                var goal = canvas.OnScreen(places[to] + new Vector2(0, DialogueEditing.HeaderHeight / 2));
                var bend = new Vector2(MathF.Max(40 * unit, MathF.Abs(goal.X - from.X) / 2), 0);
                var color = ImGui.GetColorU32(node == _dialogueNode || to == _dialogueNode ? Accent with { W = 0.9f } : Muted with { W = 0.55f });
                draw.AddBezierCubic(from, from + bend, goal - bend, goal, color, 1.6f * unit);
                draw.AddTriangleFilled(goal, goal + new Vector2(-7, -4) * unit, goal + new Vector2(-7, 4) * unit, color);
            }
        }

        void DrawNode(int number)
        {
            var node = dialogue.Nodes[number];
            var from = canvas.OnScreen(places[number]);
            var to = from + new Vector2(DialogueEditing.NodeWidth, DialogueEditing.HeightOf(node)) * unit;
            var here = talk is not null && talk.NodeName == node.Name;
            draw.AddRectFilled(from, to, ImGui.GetColorU32(EditorPalette.Color(Palette.Card)), 4 * unit);
            draw.AddRectFilled(from, new(to.X, from.Y + DialogueEditing.HeaderHeight * unit), ImGui.GetColorU32(EditorPalette.Color(here || number == 0 ? Palette.Selected : Palette.Hover)), 4 * unit, ImDrawFlags.RoundCornersTop);
            var text = ImGui.GetColorU32(ImGuiCol.Text);
            draw.AddText(font, canvas.FontSize, from + new Vector2(8 * unit, (DialogueEditing.HeaderHeight * unit - canvas.FontSize) / 2), text, drawing.Names[number] ??= EditorWidgets.FitLabel(node.Name, (DialogueEditing.NodeWidth - 16) * Scale));
            for (var row = 0; row < node.Steps.Count; row++)
            {
                var step = node.Steps[row];
                var top = from.Y + (DialogueEditing.HeaderHeight + DialogueEditing.NodePadding + row * DialogueEditing.RowHeight) * unit;
                if (Said(number, step)) draw.AddRectFilled(new(from.X + 2 * unit, top), new(to.X - 2 * unit, top + DialogueEditing.RowHeight * unit), ImGui.GetColorU32(Accent with { W = 0.35f }), 3 * unit);
                var color = step switch
                {
                    DialogueLine { Speaker: { } id } when dialogue.Speaker(id) is { } speaker => ImGui.GetColorU32(new Vector4(speaker.Color, 1)),
                    DialogueLine or DialogueChoice => text,
                    _ => ImGui.GetColorU32(Muted),
                };
                draw.AddText(font, canvas.FontSize, new(from.X + 8 * unit, top + (DialogueEditing.RowHeight * unit - canvas.FontSize) / 2), color,
                    drawing.Labels[number][row] ??= EditorWidgets.FitLabel(DialogueEditing.Describe(dialogue, step), (DialogueEditing.NodeWidth - 24) * Scale));
                if (step is DialogueChoice or DialogueJump)
                {
                    var target = step is DialogueChoice choice ? choice.Target : ((DialogueJump)step).Target;
                    if (target == DialogueAsset.End) draw.AddRectFilled(Port(number, row) - new Vector2(4, 4) * unit, Port(number, row) + new Vector2(4, 4) * unit, ImGui.GetColorU32(Muted));
                    else if (target is null) draw.AddCircle(Port(number, row), 4 * unit, ImGui.GetColorU32(Muted), 0, 1.5f * unit);
                    else draw.AddCircleFilled(Port(number, row), 4 * unit, ImGui.GetColorU32(index.ContainsKey(target) ? Accent : EditorPalette.Red));
                }
            }
            draw.AddRect(from, to, ImGui.GetColorU32(drawing.Wrong[number] ? EditorPalette.Red : here || number == _dialogueNode ? Accent : EditorPalette.Color(Palette.Border)), 4 * unit, ImDrawFlags.None, (here ? 2.5f : 1) * unit);
        }
    }

    private DialogueDrawing DrawingOf(DialogueDocument document)
    {
        var (dialogue, size) = (document.Dialogue, ImGui.GetFontSize());
        if (_dialogueDrawing is { } known && ReferenceEquals(known.Dialogue, dialogue) && known.FontSize == size) return known;
        var nodes = dialogue.Nodes;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < nodes.Count; i++) index.TryAdd(nodes[i].Name, i);
        int[] errors = [.. document.Problems.Where(problem => problem.Level == LogLevel.Error).Select(problem => problem.Line)];
        bool[] wrong = [.. nodes.Select((node, i) => errors.Any(line => line >= node.Line && (i + 1 == nodes.Count || line < nodes[i + 1].Line)))];
        return _dialogueDrawing = new(dialogue, size, DialogueEditing.Places(dialogue), index, wrong, new string?[nodes.Count], [.. nodes.Select(node => new string?[node.Steps.Count])]);
    }

    private void DrawDialogueDetails(DialogueDocument document)
    {
        var dialogue = document.Dialogue;
        var held = ImGui.IsAnyItemActive();
        DrawDialogueCast(document, held);
        if (dialogue.Nodes.Count == 0) return;
        _dialogueNode = Math.Clamp(_dialogueNode, 0, dialogue.Nodes.Count - 1);
        var node = dialogue.Nodes[_dialogueNode];
        EditorWidgets.Section(EditorIcon.MessageCircle, node.Name);
        // By number, so that a new name does not take the keyboard out of the field that was clicked next.
        ImGui.PushID(_dialogueNode);
        _textField.Field("Node", node.Name, typed => Try(() =>
        {
            if (DialogueEditing.IndexOf(document.Dialogue, node.Name) is var at and >= 0) document.Set(DialogueEditing.Rename(document.Dialogue, at, typed.Trim()));
        }));
        ImGui.PopID();
        if (_dialogueNode > 0)
        {
            if (EditorWidgets.Action("Start here")) (document, _dialogueNode) = (Changed(DialogueEditing.MakeFirst(dialogue, _dialogueNode)), 0);
            ImGui.SetItemTooltip("Makes it the node the conversation begins at.");
            ImGui.SameLine();
        }
        if (EditorWidgets.Action("Remove node", EditorTone.Danger))
        {
            document.Set(DialogueEditing.RemoveNode(dialogue, _dialogueNode));
            return;
        }
        var steps = node.Steps.ToList();
        for (var index = 0; index < steps.Count; index++)
        {
            ImGui.PushID(index);
            if (steps[index].Line == _dialogueLine && _dialogueLine > 0)
            {
                ImGui.SetNextItemOpen(true);
                ImGui.SetScrollHereY(0.2f);
                _dialogueLine = 0;
            }
            if (EditorWidgets.TreeSection(StepIcon(steps[index]), $"{DialogueEditing.Describe(dialogue, steps[index])}###step"))
            {
                // The fields of each node are their own: what was typed for one must not end up in the one that is clicked next.
                ImGui.PushID(_dialogueNode);
                steps[index] = DrawDialogueStep(document, node.Name, index, steps[index]);
                ImGui.PopID();
                var line = steps[index].Line;
                DrawDialogueProblems(document, line, line + 1);
                if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up", index > 0)) (steps[index - 1], steps[index]) = (steps[index], steps[index - 1]);
                ImGui.SameLine();
                if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move down", index < steps.Count - 1)) (steps[index + 1], steps[index]) = (steps[index], steps[index + 1]);
                ImGui.SameLine();
                if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove")) steps.RemoveAt(index);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.BeginCombo("Add", "Choose a step"))
        {
            var speaker = steps.OfType<DialogueLine>().LastOrDefault()?.Speaker ?? dialogue.Speakers.FirstOrDefault()?.Id;
            foreach (var (label, step) in new (string, DialogueStep)[]
            {
                ("Line", new DialogueLine(speaker, "…")), ("Choice", new DialogueChoice("…")), ("Set a variable", new DialogueSet(dialogue.Variables.FirstOrDefault()?.Name ?? "value", "true")),
                ("Call the game", new DialogueEvent("event")), ("Go to a node", new DialogueJump(DialogueAsset.End)), ("Go to a node if", new DialogueJump(DialogueAsset.End) { If = "true" }),
            })
                if (EditorWidgets.SelectionRow(label)) steps.Add(step);
            ImGui.EndCombo();
        }
        if (!steps.SequenceEqual(node.Steps)) document.Set(DialogueEditing.WithSteps(dialogue, _dialogueNode, steps), held);

        DialogueDocument Changed(DialogueAsset next)
        {
            document.Set(next);
            return document;
        }
    }

    private static EditorIcon StepIcon(DialogueStep step) => step switch
    {
        DialogueLine => EditorIcon.MessageCircle,
        DialogueChoice => EditorIcon.List,
        DialogueSet => EditorIcon.Settings,
        DialogueEvent => EditorIcon.Zap,
        _ => EditorIcon.GitBranch,
    };

    /// <summary>The fields of a step. The text fields change the document by themselves, once they are left.</summary>
    private DialogueStep DrawDialogueStep(DialogueDocument document, string node, int index, DialogueStep step)
    {
        var dialogue = document.Dialogue;
        switch (step)
        {
            case DialogueLine line:
                var speaker = line.Speaker;
                if (NameCombo("Speaker", "Nobody", ref speaker, dialogue.Speakers.Select(each => each.Id))) line = line with { Speaker = speaker };
                line = line with { Text = Words(line.Text) };
                var voice = line.Voice;
                if (PickAsset("Voice", "None", ref voice, _audioClips)) line = line with { Voice = voice };
                var shot = line.Shot;
                var cameras = SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.VirtualCamera is not null).Select(node => node.Name).Distinct();
                if (NameCombo("Camera", "As before", ref shot, cameras.Append("none"))) line = line with { Shot = shot };
                ImGui.SetItemTooltip("The Virtual camera on the node of this name. 'none' goes back to the game's camera.");
                var blend = line.Blend;
                if (shot is not null && EditorWidgets.DragFloat("Blend (s)", ref blend, 0.02f, 0, 60)) line = line with { Blend = MathF.Max(0, blend) };
                var seconds = line.Seconds ?? 0;
                if (EditorWidgets.DragFloat("Stays (s)", ref seconds, 0.02f, 0, 600)) line = line with { Seconds = seconds > 0 ? seconds : null };
                ImGui.SetItemTooltip("Where lines go on by themselves. 0 uses the voice, or the time it takes to read.");
                step = line;
                Typed<DialogueLine>("Key", line.Key, (now, typed) => now with { Key = OrNull(typed) });
                break;
            case DialogueChoice choice:
                choice = choice with { Text = Words(choice.Text) };
                var target = choice.Target;
                if (NameCombo("Leads to", "Goes on below", ref target, Targets())) choice = choice with { Target = target };
                step = choice;
                Typed<DialogueChoice>("Key", choice.Key, (now, typed) => now with { Key = OrNull(typed) });
                break;
            case DialogueSet set:
                Typed<DialogueSet>("Variable", set.Variable, (now, typed) => now with { Variable = DialogueEditing.Name(typed, "a variable") });
                Typed<DialogueSet>("Value", set.Value, (now, typed) => now with { Value = OrNull(typed) ?? throw new ArgumentException("A variable needs a value, such as 1 or true.") });
                break;
            case DialogueEvent call:
                Typed<DialogueEvent>("Event", call.Name, (now, typed) => now with { Name = DialogueEditing.Name(typed, "an event") });
                Typed<DialogueEvent>("Argument", call.Argument, (now, typed) => now with { Argument = typed.Trim() });
                break;
            case DialogueJump jump:
                string? goal = jump.Target;
                if (NameCombo("Goes to", null, ref goal, Targets()) && goal is not null) step = jump with { Target = goal };
                break;
        }
        Typed<DialogueStep>("Only if", step.If, (now, typed) => now with { If = OrNull(typed) });
        return step;

        IEnumerable<string> Targets() => dialogue.Nodes.Select(node => node.Name).Append(DialogueAsset.End);

        string Words(string text)
        {
            var words = text;
            return EditorWidgets.InputTextMultiline("Text", ref words, 4096, new Vector2(ImGui.GetContentRegionAvail().X * 0.62f, 54 * Scale)) ? words : text;
        }

        void Typed<T>(string label, string? text, Func<T, string, DialogueStep> change) where T : DialogueStep => _textField.Field(label, text ?? "", typed => Try(() =>
            document.Set(DialogueEditing.ChangeStep(document.Dialogue, node, index, now => now is T one ? change(one, typed) : now))));

        static string? OrNull(string typed) => typed.Trim() is { Length: > 0 } kept ? kept : null;
    }

    private void DrawDialogueCast(DialogueDocument document, bool held)
    {
        var dialogue = document.Dialogue;
        if (EditorWidgets.TreeSection(EditorIcon.PersonStanding, $"Speakers ({dialogue.Speakers.Count})###speakers"))
        {
            var speakers = dialogue.Speakers.ToList();
            for (var index = 0; index < speakers.Count; index++)
            {
                ImGui.PushID(index);
                var (name, color) = (speakers[index].Name, speakers[index].Color);
                if (EditorWidgets.InputText(speakers[index].Id, ref name, 128)) speakers[index] = speakers[index] with { Name = name };
                if (EditorWidgets.ColorEdit3("Color", ref color)) speakers[index] = speakers[index] with { Color = Vector3.Clamp(color, Vector3.Zero, Vector3.One) };
                if (EditorWidgets.Action("Remove speaker", EditorTone.Danger)) speakers.RemoveAt(index);
                ImGui.PopID();
            }
            _textField.Field("Add speaker", "", typed => Try(() => document.Set(DialogueEditing.AddSpeaker(document.Dialogue, typed))));
            ImGui.SetItemTooltip("The short name the lines use, such as guard.");
            if (!speakers.SequenceEqual(dialogue.Speakers)) document.Set(dialogue = dialogue with { Speakers = speakers }, held);
            ImGui.TreePop();
        }
        if (!EditorWidgets.TreeSection(EditorIcon.Settings, $"Variables ({dialogue.Variables.Count})###variables")) return;
        var variables = dialogue.Variables.ToList();
        for (var index = 0; index < variables.Count; index++)
        {
            ImGui.PushID(index);
            var name = variables[index].Name;
            _textField.Field(name, variables[index].Value.Literal, typed => Try(() =>
            {
                var value = DialogueExpression.Parse(typed).Evaluate(_ => false);
                document.Set(document.Dialogue with { Variables = [.. document.Dialogue.Variables.Select(each => each.Name == name ? each with { Value = value } : each)] });
            }));
            if (EditorWidgets.Action("Remove variable", EditorTone.Danger)) variables.RemoveAt(index);
            ImGui.PopID();
        }
        _textField.Field("Add variable", "", typed => Try(() => document.Set(DialogueEditing.AddVariable(document.Dialogue, typed))));
        if (!variables.SequenceEqual(dialogue.Variables)) document.Set(dialogue with { Variables = variables });
        ImGui.TreePop();
    }
}
