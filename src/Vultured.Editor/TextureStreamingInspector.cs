using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The streaming settings of an image in the asset browser.</summary>
internal sealed partial class EditorApp
{
    private void DrawTextureStreaming(AssetImportSettings settings)
    {
        var streaming = settings.Streaming ?? TextureStreamingSettings.Default;
        var mode = streaming.Mode;
        if (EnumCombo("Streaming", ref mode)) streaming = streaming with { Mode = mode };
        ImGui.SetItemTooltip("Streamed keeps only the mip levels the cameras see in memory. Automatic does that for images over 512 px with mipmaps, without sprites or point filtering. Resident keeps all of it.");
        if (mode != TextureStreamingMode.Resident)
        {
            var priority = streaming.Priority;
            if (EditorWidgets.DragInt("Streaming priority", ref priority, 0.05f, -TextureStreamingSettings.MaxPriority, TextureStreamingSettings.MaxPriority))
                streaming = streaming with { Priority = Math.Clamp(priority, -TextureStreamingSettings.MaxPriority, TextureStreamingSettings.MaxPriority) };
            ImGui.SetItemTooltip("How many mip levels sharper than the others it stays when the texture memory runs out.");
            var minimum = streaming.MinimumMip ?? -1;
            if (EditorWidgets.DragInt("Minimum mip", ref minimum, 0.05f, -1, TextureStreamingSettings.MaxMinimumMip, minimum < 0 ? "Automatic" : "%d"))
                streaming = streaming with { MinimumMip = minimum < 0 ? null : Math.Min(minimum, TextureStreamingSettings.MaxMinimumMip) };
            ImGui.SetItemTooltip("The level that never leaves memory: 1 is half of each side, 2 a quarter. Automatic keeps 64 px.");
        }
        if (streaming != (settings.Streaming ?? TextureStreamingSettings.Default))
            _importDraft = _importDraft! with { Streaming = streaming == TextureStreamingSettings.Default ? null : streaming };
    }
}
