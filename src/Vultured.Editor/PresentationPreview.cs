namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly Dictionary<Node, (WorldTextSettings Settings, int Texts, WorldText Text)> _textPreview = [];
    private readonly SceneNodeList _textNodes = new(node => node.Components?.WorldText is not null);
    private Scene? _textPreviewScene;

    private void UpdatePresentationPreview()
    {
        UpdatePreviewTexts();
        UpdateConstraintPreview();
        UpdateFracturePreview();
        if (_textPreviewScene != _editScene)
        {
            _textPreview.Clear();
            _textPreviewScene = _editScene;
        }

        var authored = _textNodes.Of(_editScene, SceneVersion);
        foreach (var node in _textPreview.Keys.Where(node => !authored.Contains(node)).ToArray())
        {
            _editScene.WorldTexts.Remove(_textPreview[node].Text);
            _textPreview.Remove(node);
        }
        foreach (var node in authored)
        {
            var settings = node.Components!.WorldText!;
            if (_textPreview.TryGetValue(node, out var current) && current.Settings == settings && (settings.TextKey is null || current.Texts == _previewTextsVersion)) continue;
            var text = SceneRuntime.CreateWorldText(node, settings);
            if (settings.TextKey is { } key) text.Text = _previewTexts.Text(key);
            if (current.Text is not null) _editScene.WorldTexts.Remove(current.Text);
            _textPreview[node] = (settings, _previewTextsVersion, text);
            _editScene.WorldTexts.Add(text);
        }
    }
}
