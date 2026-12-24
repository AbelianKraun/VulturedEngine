using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private WebSettings _buildWeb = new();

    private void DrawWebBuildForm()
    {
        var web = _buildWeb;
        var (ratio, orientation, fullscreen, installable) = (web.MaxPixelRatio, web.Orientation, web.FullscreenOnTap, web.Installable);
        var (use, mobileRatio, quality) = (web.Mobile.Use, web.Mobile.MaxPixelRatio, web.Mobile.Quality);
        EditorWidgets.Section(EditorIcon.Settings, "Phones and sharp screens");
        EditorWidgets.DragFloat("Pixel ratio limit", ref ratio, 0.05f, 0, 8);
        ImGui.SetItemTooltip("The most pixels drawn to a CSS pixel. 0 draws all the screen has.");
        EnumCombo("Orientation", ref orientation);
        ImGui.SetItemTooltip("Held while the game is in fullscreen or installed, where the browser allows it.");
        EditorWidgets.CheckProperty("Fullscreen on first tap", ref fullscreen);
        EnumCombo("Mobile preset", ref use);
        ImGui.SetItemTooltip("Auto uses it on phones and tablets. ?mobile in the address turns it on anywhere for a test.");
        if (use != MobilePresetUse.Never)
        {
            EditorWidgets.DragFloat("Mobile pixel ratio limit", ref mobileRatio, 0.05f, 0, 8);
            EditorWidgets.TextProperty("Mobile quality", ref quality, 64, width: 156);
            ImGui.SetItemTooltip("The quality tier a new player starts with, such as Low.");
        }
        EditorWidgets.CheckProperty("Installable web app", ref installable);
        ImGui.SetItemTooltip("Writes a web app manifest and icons, so the browser can install the game.");
        if (installable) EditorWidgets.TextProperty("Application icon (Assets/)", ref _buildIcon, 512, width: 156);
        _buildWeb = web with
        {
            MaxPixelRatio = ratio, Orientation = orientation, FullscreenOnTap = fullscreen, Installable = installable,
            Mobile = new(use, mobileRatio, quality),
        };
    }

    /// <summary>The web settings to save, or null when they are the defaults.</summary>
    private WebSettings? WebBuildOptions()
    {
        _buildWeb.Validate();
        return _buildWeb == new WebSettings() ? null : _buildWeb;
    }
}
