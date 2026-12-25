using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vultured.Editor;
using ImGuiNET;

namespace Vultured.Tests;

// ImGui keeps one current context per process: tests that create one must not run in parallel.
[Collection("ImGui context")]
public class EditorDesignTests
{
    [Fact]
    public void PanelsUseSharedControls()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vultured.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var editor = Path.Combine(root.FullName, "src", "Vultured.Editor");
        string[] widgetModules = ["EditorWidgets.cs", "EditorWidgets.Fields.cs", "EditorWidgets.Windows.cs"];
        var rawControl = new Regex(@"\bImGui\s*\.\s*(?:CollapsingHeader|Button|SmallButton|Checkbox|Selectable|TreeNode(?:Ex)?|DragFloat[234]?|DragInt|Combo)\s*\(");
        var violations = Directory.EnumerateFiles(editor, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(editor, path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(path => !widgetModules.Contains(Path.GetFileName(path)))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (line, index))
                .Where(entry => rawControl.IsMatch(entry.line))
                .Select(entry => $"{Path.GetFileName(path)}:{entry.index + 1}")).ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    /// <summary>ImGui reads these texts as printf formats, so a % in a name or a translation crashes the editor. Only a plain literal is safe.</summary>
    [Fact]
    public void Text_from_a_project_never_reaches_ImGui_as_a_format()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Vultured.slnx"))) root = root.Parent!;
        const string literal = @"""(?:[^""\\%]|\\.)*""";
        const string safe = $@"{literal}(?:\s*\+\s*{literal})*\s*\)";
        var formatted = new Regex($@"\bImGui\.(?:TextColored\((?![^"";]*?,\s*{safe})|(?:Text|TextWrapped|TextDisabled|BulletText|SetTooltip|SetItemTooltip)\((?!\s*{safe}))");
        Assert.Matches(formatted, "ImGui.TextWrapped($\"{language}: {shown}\");");
        Assert.Matches(formatted, "ImGui.TextColored(Muted, \"Half of \" + name);");
        Assert.Matches(formatted, "ImGui.SetItemTooltip(\"100% of it.\");");
        Assert.Matches(formatted, "ImGui.TextColored(Muted, text); Draw(text, \"Live\");");
        Assert.DoesNotMatch(formatted, "ImGui.TextColored(Muted, \"Live\");");
        var violations = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Vultured.Editor"), "*.cs").SelectMany(path =>
        {
            var source = File.ReadAllText(path);
            return formatted.Matches(source).Select(match => $"{Path.GetFileName(path)}:{source.AsSpan(0, match.Index).Count('\n') + 1}");
        }).ToArray();
        Assert.True(violations.Length == 0, "Use EditorWidgets.WrappedText, ColoredText or SetItemTooltip." + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Large_thumbnail_grids_share_samples_and_keep_indices_inside_each_draw_command()
    {
        var previous = ImGui.GetCurrentContext();
        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext(context);
        try
        {
            var io = ImGui.GetIO();
            io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
            io.DisplaySize = new(800, 600);
            io.Fonts.GetTexDataAsRGBA32(out IntPtr _, out _, out _);
            ImGui.NewFrame();
            var draw = ImGui.GetForegroundDrawList();
            var pixels = Enumerable.Repeat(0xff8090a0u, 48 * 48).ToArray();
            var preview = new AssetPreview("Test", 48, 48, pixels);
            for (var index = 0; index < 40; index++)
                preview.DrawAt(draw, new Vector2(index % 8, index / 8) * 90, 80);
            ImGui.EndFrame();

            Assert.InRange(draw.VtxBuffer.Size, pixels.Length * 40, (pixels.Length + 100) * 40);
            Assert.True(draw.CmdBuffer.Size > 1);
            for (var row = 0; row < draw.CmdBuffer.Size; row++)
            {
                var command = draw.CmdBuffer[row];
                var end = row + 1 == draw.CmdBuffer.Size ? draw.VtxBuffer.Size : (int)draw.CmdBuffer[row + 1].VtxOffset;
                var maximum = 0;
                for (var i = 0; i < command.ElemCount; i++)
                    maximum = Math.Max(maximum, (int)draw.IdxBuffer[(int)command.IdxOffset + i]);
                Assert.Equal(end - 1, (int)command.VtxOffset + maximum);
            }
        }
        finally
        {
            ImGui.DestroyContext(context);
            ImGui.SetCurrentContext(previous);
        }
    }

    [Fact]
    public void A_text_that_is_too_long_for_its_lines_ends_in_an_ellipsis()
    {
        var previous = ImGui.GetCurrentContext();
        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext(context);
        try
        {
            var io = ImGui.GetIO();
            io.DisplaySize = new(800, 600);
            io.Fonts.AddFontDefault();
            io.Fonts.Build();
            ImGui.NewFrame();
            const string text = "A small level with a character that walks, jumps and collects coins on the way to the exit.";
            var shown = EditorWidgets.FitLines(text, 200, 2);
            Assert.EndsWith("…", shown);
            Assert.StartsWith(shown[..^1], text);
            Assert.InRange(ImGui.CalcTextSize(shown, false, 200).Y, 1.5f * ImGui.GetTextLineHeight(), 2.5f * ImGui.GetTextLineHeight());
            Assert.Equal("Two words", EditorWidgets.FitLines("Two words", 200, 2));
            ImGui.EndFrame();
        }
        finally
        {
            ImGui.DestroyContext(context);
            ImGui.SetCurrentContext(previous);
        }
    }

    [Fact]
    public void A_number_too_small_to_show_reads_0_and_stays_what_it_is_when_another_axis_changes()
    {
        Assert.Equal("0", EditorWidgets.ShownZero(-0.0f).ToString("R", CultureInfo.InvariantCulture));
        Assert.Equal(0, EditorWidgets.ShownZero(-0.0004f));
        Assert.Equal(-0.001f, EditorWidgets.ShownZero(-0.001f));
        Assert.Equal(0.0004f, EditorWidgets.ShownZero(0.0004f));
        Assert.Equal(new Vector4(-0.0004f, 5, 0, 0), EditorWidgets.Written(new(-0.0004f, 1, 0, 0), new(0, 5, 0, 0)));
    }

    [Fact]
    public void EditorStyleScalesFromLogicalSizes()
    {
        var previous = ImGui.GetCurrentContext();
        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext(context);
        try
        {
            var palette = EditorPalette.For(EditorTheme.Charcoal);
            foreach (var scale in new[] { 1f, 1.5f, 1f })
            {
                ImGui.GetIO().FontGlobalScale = scale;
                EditorStyle.Apply(palette);
                var style = ImGui.GetStyle();
                Assert.Equal(10 * scale, style.WindowRounding);
                Assert.Equal(8 * scale, style.PopupRounding);
                Assert.Equal(4 * scale, style.DockingSeparatorSize);
                Assert.Equal(2 * scale, style.TabBarOverlineSize);
            }
        }
        finally
        {
            ImGui.DestroyContext(context);
            ImGui.SetCurrentContext(previous);
        }
    }

    [Fact]
    public void AllThemesCoverEveryImGuiColorAndTextMeetsContrastTargets()
    {
        var canvases = new HashSet<uint>();
        foreach (var theme in Enum.GetValues<EditorTheme>())
        {
            var palette = EditorPalette.For(theme);
            Assert.True(canvases.Add(palette.Canvas), theme.ToString());
            for (var color = ImGuiCol.Text; color < ImGuiCol.COUNT; color++)
            {
                var rgba = palette.ImGuiColor(color);
                Assert.True(float.IsFinite(rgba.X + rgba.Y + rgba.Z + rgba.W), $"{theme}: {color}");
            }

            var text = EditorPalette.Color(palette.Text);
            uint[] backgrounds = [palette.Chrome, palette.Canvas, palette.Dock, palette.Card, palette.Field,
                palette.TabStrip, palette.Hover, palette.Selected];
            foreach (var background in backgrounds)
                Assert.True(Contrast(text, EditorPalette.Color(background)) >= 7, $"{theme}: #{background:x6}");
            Assert.True(Contrast(EditorPalette.Muted, EditorPalette.Color(palette.Card)) >= 4.5, theme.ToString());
            var fill = EditorPalette.Color(palette.AccentStrong);
            var ink = EditorPalette.PrimaryText(fill);
            Assert.True(Contrast(ink, fill) >= 4.5, $"{theme} primary action");
            Assert.True(Contrast(ink, Vector4.Lerp(fill, Vector4.One, .08f)) >= 4.5, $"{theme} hovered primary action");
        }
    }

    [Fact]
    public void EveryNamedEditorIconResolvesToTheBundledLucideCodePoint()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Fonts", "codepoints.json");
        using var glyphs = JsonDocument.Parse(File.ReadAllText(source));
        foreach (var icon in Enum.GetValues<EditorIcon>())
        {
            var name = Regex.Replace(icon.ToString(), "(?<=[a-z])(?=[A-Z0-9])", "-").ToLowerInvariant();
            Assert.Equal(glyphs.RootElement.GetProperty(name).GetInt32(), (int)icon);
            Assert.Equal((char)icon, Assert.Single(EditorWidgets.Glyph(icon)));
        }
    }

    private static double Contrast(Vector4 first, Vector4 second)
    {
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);

        static double Luminance(Vector4 color) =>
            .2126 * Linear(color.X) + .7152 * Linear(color.Y) + .0722 * Linear(color.Z);

        static double Linear(double value) => value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
    }
}
