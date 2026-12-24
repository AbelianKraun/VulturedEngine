namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly Dictionary<Node, (WorldTextSettings Settings, WorldText Text)> _textPreview = [];
    private Scene? _textPreviewScene;

    private void UpdatePresentationPreview()
    {
        UpdateConstraintPreview();
        UpdateFracturePreview();
        if (_textPreviewScene != _editScene)
        {
            _textPreview.Clear();
            _textPreviewScene = _editScene;
        }

        var authored = SceneEditing.Traverse(_editScene.Root)
            .Where(node => node.Components?.WorldText is not null).ToHashSet();
        foreach (var node in _textPreview.Keys.Where(node => !authored.Contains(node)).ToArray())
        {
            _editScene.WorldTexts.Remove(_textPreview[node].Text);
            _textPreview.Remove(node);
        }
        foreach (var node in authored)
        {
            var settings = node.Components!.WorldText!;
            if (_textPreview.TryGetValue(node, out var current) && current.Settings == settings) continue;
            var text = SceneRuntime.CreateWorldText(node, settings);
            if (current.Text is not null) _editScene.WorldTexts.Remove(current.Text);
            _textPreview[node] = (settings, text);
            _editScene.WorldTexts.Add(text);
        }
    }
}
