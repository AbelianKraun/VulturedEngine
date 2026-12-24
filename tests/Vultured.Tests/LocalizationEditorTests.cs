using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>String tables in a project: the tools that edit them, the Problems list, and what a build carries.</summary>
public sealed class LocalizationEditorTests : IDisposable
{
    private const string Table = "Texts/menu.strings.csv";
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-localization-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public LocalizationEditorTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Localization", demo: false);
        _assets = new ProjectAssets(_project.Assets);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string tool, object args) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(tool, JsonSerializer.SerializeToElement(args), default), Workspace.Json);

    private async Task Menu()
    {
        await Call("strings_create", new { asset = Table, languages = new[] { "en", "de" } });
        await Call("strings_set", new { key = "menu.play", texts = new { en = "Play", de = "Spielen" }, comment = "Main menu" });
        await Call("strings_set", new { key = "menu.quit", texts = new { en = "Quit, {name}" } });
    }

    private StringTable Read() => _assets.ReadStringTable(Table);

    [Fact]
    public async Task The_tools_edit_a_table()
    {
        await Menu();
        var rows = await Call("strings_read", new { missing = "de" });
        Assert.Equal("menu.quit", Assert.Single(rows.GetProperty("strings").EnumerateArray()).GetProperty("key").GetString());
        await Call("strings_language", new { language = "pl" });
        await Call("strings_set", new { key = "menu.lives", plural = "Few", texts = new { pl = "{count} życia" } });
        await Call("strings_rename", new { key = "menu.quit", name = "menu.exit" });
        Assert.Equal(["en", "de", "pl"], Read().Languages);
        Assert.Equal("{count} życia", Read().Find("menu.lives").Single()["pl"]);
        Assert.Equal("Quit, {name}", Read().Find("menu.exit").Single()["en"]);
        await Call("strings_remove", new { key = "menu.lives" });
        Assert.Empty(Read().Find("menu.lives"));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("strings_set", new { key = "menu.play", texts = new { fr = "Jouer" } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("strings_set", new { key = "menu.logo", type = "Asset", texts = new { en = "nothing.png" } }));
        var list = await Call("strings_list", new { });
        Assert.Equal(1, list.GetProperty("tables")[0].GetProperty("missing").GetProperty("de").GetInt32());
    }

    [Fact]
    public async Task A_translator_gets_a_file_and_its_texts_come_back()
    {
        await Menu();
        await Call("strings_export", new { output = "out/menu.csv" });
        var file = Path.Combine(_path, "out", "menu.csv");
        File.WriteAllText(file, File.ReadAllText(file).Replace("Quit, {name}\",", "Quit, {name}\",\"Ende, {name}\"").Replace("key,comment,en,de", "key,comment,en,de") + "menu.new,,,Neu\n");
        var result = await Call("strings_import", new { source = "out/menu.csv" });
        Assert.Equal(2, result.GetProperty("result").GetProperty("changed").GetInt32());
        Assert.Equal(("Ende, {name}", "Neu", "Play"), (Read().Find("menu.quit")[0]["de"], Read().Find("menu.new")[0]["de"], Read().Find("menu.play")[0]["en"]));
        await Assert.ThrowsAsync<IOException>(() => Call("strings_export", new { output = "out/menu.csv" }));
    }

    [Fact]
    public void A_text_gets_plural_forms_where_it_is_and_gives_them_back()
    {
        var table = StringTable.ParseCsv("key,comment,en,pl\nfirst,,1,1\ncoins,Purse,{count} coins,{count} monet\nlast,,2,2\n");
        StringTableEditing.MakePlural(table, "coins");
        Assert.Equal(["first", "coins One", "coins Few", "coins Many", "coins Other", "last"], table.Rows.Select(row => $"{row.Key} {row.Plural}".Trim()));
        Assert.Equal(("{count} coins", "Purse"), (table.Find("coins")[^1]["en"], table.Find("coins")[0].Comment));
        Assert.False(StringTableEditing.Needs(table.Find("coins")[1], "en"));
        StringTableEditing.MakeSingle(table, "coins");
        Assert.Equal(["first", "coins", "last"], table.Rows.Select(row => row.Key));
        Assert.Equal(("{count} monet", "Purse"), (table.Find("coins")[0]["pl"], table.Find("coins")[0].Comment));
    }

    [Fact]
    public void A_text_with_line_breaks_fits_a_cell_and_comes_back()
    {
        const string text = "One\\two\nthree\\n";
        Assert.DoesNotContain('\n', StringTableEditing.ToLine(text));
        Assert.Equal(text, StringTableEditing.FromLine(StringTableEditing.ToLine(text)));
    }

    [Fact]
    public async Task Missing_texts_keys_and_files_are_problems()
    {
        await Menu();
        File.WriteAllText(Path.Combine(_project.Assets, "Texts", "menu.strings.csv"), """
            key,type,en,de
            menu.play,,Play,
            menu.hello,,"Hello, {name}","Hallo, {nmae}"
            menu.logo,asset,Texts/gone.png,
            """);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Scripts"));
        File.WriteAllText(Path.Combine(_project.Assets, "Scripts", "Menu.cs"), "// menu\nvar text = App.Localization.Text(\"menu.gone\") + App.Localization.Text(\"menu.play\");\n");
        var scene = _project.Settings.StartupScene;
        var id = (await Call("node_add", new { scene, name = "Label" })).GetProperty("changed").GetProperty("id").GetString()!;
        await Call("component_set", new { scene, nodeId = id, component = "widget", settings = new { textKey = "menu.nothing", tooltipKey = "menu.play" } });

        var problems = ProjectScan.Run(_project, null);
        Assert.Contains(problems, problem => problem is { Asset: Table, Level: LogLevel.Warning } && problem.Message.Contains("lacks 2 of 3") && problem.Message.Contains("menu.play"));
        Assert.Contains(problems, problem => problem.Asset == Table && problem.Message.Contains("'nmae'"));
        Assert.Contains(problems, problem => problem is { Asset: Table, Level: LogLevel.Error } && problem.Message.Contains("Texts/gone.png"));
        Assert.Equal(Guid.Parse(id), Assert.Single(problems, problem => problem.Message.Contains("'menu.nothing'")).NodeId);
        Assert.Equal(("Assets/Scripts/Menu.cs", 2), Assert.Single(problems, problem => problem.Message.Contains("'menu.gone'")) is var script ? (script.File, script.Line) : default);
        Assert.DoesNotContain(problems, problem => problem.Message.Contains("No string table has the text 'menu.play'"));

        File.WriteAllText(Path.Combine(_project.Assets, "Texts", "menu.strings.csv"), "nokey\n");
        Assert.Contains(ProjectScan.Run(_project, null), problem => problem is { Asset: Table, Level: LogLevel.Error } && problem.Message.Contains("Cannot read the string table"));
    }

    [Fact]
    public async Task A_build_carries_the_tables_their_assets_and_the_fonts()
    {
        await Menu();
        File.WriteAllBytes(Path.Combine(_project.Assets, "play-de.wav"), Convert.FromBase64String("UklGRiYAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YQIAAAAAAA=="));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-Regular.ttf"), Path.Combine(_project.Assets, "inter.ttf"));
        await Call("strings_set", new { key = "menu.voice", type = "Asset", texts = new { de = "play-de.wav" } });
        await Call("project_localization_set", new { startLanguage = "de", fonts = new[] { "inter.ttf" } });
        await Assert.ThrowsAnyAsync<Exception>(() => Call("project_localization_set", new { fonts = new[] { "play-de.wav" } }));

        var shipped = BuildExport.Requested(_project, _assets, [], [], []).Select(asset => asset.Key).ToArray();
        foreach (var key in new[] { Table, "play-de.wav", "inter.ttf" }) Assert.Contains(key, shipped);
        var settings = _project.ReadLocalization(_project.Settings)!;
        Assert.Equal(("de", Table, "inter.ttf"), (settings.StartLanguage, Assert.Single(settings.Tables!), Assert.Single(settings.Fonts)));

        // A move keeps the table and the settings right.
        using (_project.Lock()) _assets.MoveAsset("play-de.wav", "Texts/voice.wav");
        Assert.Equal("Texts/voice.wav", Read().Find("menu.voice")[0]["de"]);
        Assert.Contains("Assets/" + Table, _assets.ReferencesTo("Texts/voice.wav"));
    }

    [Fact]
    public void A_typed_cell_goes_into_the_table_as_it_is_now()
    {
        var typed = new StringCell(Table, "menu.play", null, "de", @"Los\ngeht's");
        // Another program added a row before it while it was typed.
        var table = StringTable.ParseCsv("key,comment,en,de\nmenu.new,,New,\nmenu.play,,Play,Spielen\n");
        Assert.True(StringTableEditing.Apply(table, typed));
        Assert.Equal(("Los\ngeht's", "New"), (table.Find("menu.play")[0]["de"], table.Find("menu.new")[0]["en"]));
        Assert.False(StringTableEditing.Apply(table, typed));
        Assert.True(StringTableEditing.Apply(table, typed with { Language = "", Text = "Main menu" }));
        Assert.Equal("Main menu", table.Find("menu.play")[0].Comment);
        table.Remove("menu.play");
        Assert.Contains("Los", Assert.Throws<ArgumentException>(() => StringTableEditing.Apply(table, typed)).Message);
    }
}
