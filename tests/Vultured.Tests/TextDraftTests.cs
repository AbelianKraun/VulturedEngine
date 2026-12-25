using System.Numerics;
using ImGuiNET;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The text fields of the Animator, Logic graph and Dialogue windows, which store a name once they are left.</summary>
[Collection("ImGui context")]
public sealed class TextDraftTests : IDisposable
{
    private readonly IntPtr _context = ImGui.CreateContext();
    private readonly TextDraft _field = new();
    private readonly Dictionary<string, string> _names = new() { ["alpha"] = "Alpha", ["beta"] = "Beta" };
    private string? _shown = "alpha";

    public TextDraftTests()
    {
        ImGui.SetCurrentContext(_context);
        var io = ImGui.GetIO();
        io.DisplaySize = new(400, 300);
        io.Fonts.GetTexDataAsRGBA32(out IntPtr _, out _, out _);
        Frame();
    }

    public void Dispose() => ImGui.DestroyContext(_context);

    /// <summary>One frame of a window with a box that selects Beta and the name of what is selected, as the graph windows draw them.</summary>
    private void Frame()
    {
        ImGui.GetIO().DeltaTime = 1 / 60f;
        ImGui.NewFrame();
        _field.Update();
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new(400, 300));
        ImGui.Begin("Graph", ImGuiWindowFlags.NoDecoration);
        ImGui.SetCursorPos(new(10, 100));
        ImGui.InvisibleButton("##canvas", new(300, 100));
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _shown = ImGui.GetMousePos().X < 100 ? "beta" : null;
        ImGui.SetCursorPos(new(10, 10));
        if (_shown is { } node)
        {
            ImGui.PushID(node);
            _field.Field("##name", _names[node], typed => _names[node] = typed);
            ImGui.PopID();
        }
        ImGui.End();
        ImGui.EndFrame();
    }

    private void Click(float x, float y)
    {
        ImGui.GetIO().AddMousePosEvent(x, y);
        Frame();
        ImGui.GetIO().AddMouseButtonEvent(0, true);
        Frame();
        ImGui.GetIO().AddMouseButtonEvent(0, false);
        Frame();
    }

    private void Type(string text)
    {
        ImGui.GetIO().AddInputCharactersUTF8(text);
        for (var frame = 0; frame < 3; frame++) Frame();
    }

    private void Press(ImGuiKey key)
    {
        ImGui.GetIO().AddKeyEvent(key, true);
        Frame();
        ImGui.GetIO().AddKeyEvent(key, false);
        Frame();
        Frame();
    }

    [Theory]
    [InlineData(50, "beta")]
    [InlineData(200, null)]
    public void What_is_typed_stays_with_its_own_thing_when_a_click_selects_another(float x, string? shown)
    {
        Click(20, 20);
        Type("Gamma");
        Assert.Equal("Alpha", _names["alpha"]);
        Click(x, 150);
        Frame();
        Assert.Equal(shown, _shown);
        Assert.Contains("Gamma", _names["alpha"]);
        Assert.Equal("Beta", _names["beta"]);
    }

    [Fact]
    public void Enter_stores_the_text_and_escape_gives_it_up()
    {
        Click(20, 20);
        Type("Gamma");
        Press(ImGuiKey.Enter);
        var kept = _names["alpha"];
        Assert.Contains("Gamma", kept);
        Click(20, 20);
        Type("Delta");
        Press(ImGuiKey.Escape);
        Assert.Equal(kept, _names["alpha"]);
    }

    [Fact]
    public void A_text_that_is_still_typed_is_stored_before_another_file_opens()
    {
        Click(20, 20);
        Type("Gamma");
        _field.Commit();
        Assert.Contains("Gamma", _names["alpha"]);
    }

    [Fact]
    public void A_refused_name_says_why()
    {
        Assert.Null(TextDraft.Refusal("layer", "Arms", ["Legs"]));
        Assert.Equal("The layer needs a name.", TextDraft.Refusal("layer", " ", []));
        Assert.Equal("There is already a layer 'Arms'.", TextDraft.Refusal("layer", "Arms", ["Arms"]));
    }
}
