using ImGuiNET;

namespace Vultured.Editor;

// File > Save project as template, and the previews of the New project form.
internal sealed partial class EditorApp
{
    private const string TemplateDialog = "Save project as template";
    private readonly ProjectTemplates _templates = ProjectTemplates.ForUser();
    private TemplatePreviews? _templatePreviews;
    private bool _showTemplateDialog;
    private string _templateName = "";
    private string _templateDescription = "";
    private string _templateTags = "";
    private string _templateOutput = "";
    private bool _templateWeb;
    private bool _templateCapture = true;

    private TemplatePreviews TemplatePreviews => _templatePreviews ??= Own(new TemplatePreviews(Device, Ui));

    private void ShowTemplateDialog()
    {
        _templateName = _project.Settings.Name;
        _templateWeb = _project.Settings.Build?.Runtime == PlayerPublish.WebRid;
        _templateOutput = "";
        _showTemplateDialog = true;
    }

    private void DrawTemplateDialog()
    {
        if (_showTemplateDialog)
        {
            ImGui.OpenPopup(TemplateDialog);
            _showTemplateDialog = false;
        }
        if (!EditorWidgets.BeginDialog(TemplateDialog, 480)) return;
        EditorWidgets.EmptyState("New projects can start from a copy of this one. Build outputs, caches and the editor layout stay out.");
        if (HasUnsavedScenes) EditorWidgets.ErrorText("Unsaved scene changes are not included. Save them first to keep them.");
        Label("Name");
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputText("##templateName", ref _templateName, 128);
        Label("Description");
        EditorWidgets.InputTextMultiline("##templateDescription", ref _templateDescription, 1024, new(-1, 64 * Scale));
        Label("Tags");
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##templateTags", "Separated by commas, such as 3D, Puzzle", ref _templateTags, 256, ImGuiInputTextFlags.None);
        Label("Save to");
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##templateOutput", "Your templates, or a new .zip file (absolute, or beside the project)", ref _templateOutput, 2048, ImGuiInputTextFlags.None);
        EditorWidgets.Toggle("Works in the web player", ref _templateWeb);
        EditorWidgets.Toggle("Take the preview from the startup scene", ref _templateCapture);
        if (EditorWidgets.Dialog("Save template", EditorTone.Primary, Editing && !string.IsNullOrWhiteSpace(_templateName)))
        {
            var output = TemplateTools.OutputPath(_project, _templateOutput);
            var manifest = TemplateTools.Manifest(_templateName, _templateDescription.Trim(),
                _templateTags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), _templateWeb);
            var capture = _templateCapture;
            BeginJob(() => TemplateTools.Save(_templates, _project, manifest, preview: null, capture, output, _shutdown.Token),
                saved => Report($"Saved the template {saved}"), "Saving the template");
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog()) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();

        static void Label(string text) => EditorWidgets.ColoredText(EditorPalette.Muted, text);
    }
}
