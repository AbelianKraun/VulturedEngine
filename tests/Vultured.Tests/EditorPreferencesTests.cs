using ImGuiNET;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class EditorPreferencesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vultured-preferences-").FullName;
    private readonly string _path;
    private static readonly EditorShortcut CustomSave = new(ImGuiKey.W, Ctrl: true, Shift: true);

    public EditorPreferencesTests()
    {
        _path = Path.Combine(_folder, EditorPreferences.FileName);
        var preferences = new EditorPreferences { Theme = EditorTheme.Ocean, SnapMove = .25f, LayoutVersion = EditorDock.LayoutVersion };
        preferences.Shortcuts[EditorCommand.Save] = CustomSave;
        preferences.Save(_path);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_damaged_file_is_kept_beside_the_defaults_that_replace_it()
    {
        var damaged = File.ReadAllText(_path).TrimEnd()[..^1];
        File.WriteAllText(_path, damaged);

        var preferences = EditorPreferences.Open(_path, out var problem);
        preferences.Save(_path);

        Assert.Equal(EditorTheme.Vultured, preferences.Theme);
        Assert.Contains(EditorPreferences.FileName + ".bak", problem);
        Assert.Equal(damaged, File.ReadAllText(_path + ".bak"));
        Assert.False(EditorDock.NeedsReset("[Docking][Data]", preferences.LayoutVersion), "The layout is in another file and stays.");
    }

    [Fact]
    public void Values_of_another_version_are_skipped_and_the_rest_is_read()
    {
        var json = JsonNode.Parse(File.ReadAllText(_path))!.AsObject();
        json["shortcuts"]!["FutureCommand"] = json["shortcuts"]!["Save"]!.DeepClone();
        json["theme"] = "Graphite";
        File.WriteAllText(_path, json.ToJsonString());

        var preferences = EditorPreferences.Open(_path, out var problem);

        Assert.Equal(CustomSave, preferences.Shortcut(EditorCommand.Save));
        Assert.Equal(.25f, preferences.SnapMove);
        Assert.Equal(EditorDock.LayoutVersion, preferences.LayoutVersion);
        Assert.Contains("FutureCommand", problem);
        Assert.Contains("theme", problem);
        Assert.Contains("Graphite", File.ReadAllText(_path + ".bak"));
    }

    [Fact]
    public void A_good_file_makes_no_copy()
    {
        Assert.Equal(EditorTheme.Ocean, EditorPreferences.Open(_path, out var problem).Theme);
        Assert.Null(problem);
        Assert.False(File.Exists(_path + ".bak"));
    }
}
