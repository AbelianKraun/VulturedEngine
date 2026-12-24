using System.Numerics;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

namespace Vultured.Tests;

/// <summary>String tables, the language of the game and what follows it, as scripts and players use them.</summary>
public sealed class LocalizationTests
{
    private const string Shop = """
        key,plural,type,comment,en,de,pl,ar
        shop.title,,,On the door,Shop,Laden,Sklep,متجر
        shop.hello,,,,"Hello, {name}!","Hallo, {name}!",,
        shop.coins,one,,,{count} coin,{count} Münze,{count} moneta,عملة واحدة
        shop.coins,few,,,,,{count} monety,{count} عملات
        shop.coins,many,,,,,{count} monet,{count} عملة
        shop.coins,other,,,{count} coins,{count} Münzen,{count} monety,{count} عملة
        shop.sign,,asset,,signs/shop.png,signs/laden.png,,
        """;

    private static Localization Game(string? language = null)
    {
        var texts = new Localization();
        texts.Add("shop", StringTable.ParseCsv(Shop));
        if (language is not null) texts.Language = language;
        return texts;
    }

    [Fact]
    public void Texts_come_with_their_arguments_and_the_plural_form_of_the_language()
    {
        var texts = Game();
        Assert.Equal(("en", "Shop"), (texts.Language, texts.Text("shop.title")));
        Assert.Equal("Hello, Ada!", texts.Text("shop.hello", ("name", "Ada")));
        Assert.Equal(["1 coin", "2 coins"], [texts.Plural("shop.coins", 1), texts.Plural("shop.coins", 2)]);
        texts.Language = "pl";
        Assert.Equal(["1 moneta", "3 monety", "5 monet", "22 monety", "12 monet"], new[] { 1, 3, 5, 22, 12 }.Select(count => texts.Plural("shop.coins", count)));
        // The language it is written in stands in for what Polish lacks, and the key for what no table has.
        Assert.Equal(("Hello, Ada!", "shop.exit"), (texts.Text("shop.hello", ("name", "Ada")), texts.Text("shop.exit")));
        Assert.False(texts.Has("shop.exit"));
    }

    [Fact]
    public void Numbers_are_written_as_in_the_language_and_braces_can_be_text()
    {
        var texts = Game("de");
        texts.Set("price", "{price:0.00} € {{net}}");
        Assert.Equal("12,50 € {net}", texts.Text("price", ("price", 12.5f)));
        texts.Language = "en";
        Assert.Equal("12.50 €", Priced(texts));
        // What is not given stays to be seen.
        Assert.Equal("{price:0.00} €", texts.Text("price"));

        static string Priced(Localization texts)
        {
            texts.Set("price", "{price:0.00} €");
            return texts.Text("price", ("price", 12.5f));
        }
    }

    [Fact]
    public void An_asset_has_a_file_for_each_language()
    {
        var texts = Game("de");
        Assert.Equal("signs/laden.png", texts.Asset("shop.sign"));
        texts.Language = "pl";
        Assert.Equal("signs/shop.png", texts.Asset("shop.sign"));
        Assert.Throws<KeyNotFoundException>(() => texts.Asset("shop.title"));
    }

    [Fact]
    public void A_language_takes_the_nearest_one_the_game_has()
    {
        var texts = Game();
        texts.Language = "de-AT";
        Assert.Equal("de", texts.Language);
        Assert.Throws<ArgumentException>(() => texts.Language = "fr");
        Assert.Equal("de", texts.Language);
        texts.Language = "ar";
        Assert.True(texts.IsRightToLeft);
        Assert.Equal("العربية", texts.NameOf("ar"));
        // A stand-in language that shows where a text is too long or not in a table.
        texts.Language = Localization.Pseudo;
        Assert.Matches(@"^\[Hé.* Ada!.*~+\]$", texts.Text("shop.hello", ("name", "Ada")));
    }

    /// <summary>The example of docs/LOCALIZATION.md: a counter whose label follows the language and the number of coins.</summary>
    private sealed class CoinCounter : Behaviour
    {
        public int Coins = 1;
        public int Changes;
        private Label _label = null!;

        public override void Start()
        {
            App.Localization.Add("shop", StringTable.ParseCsv(Shop));
            _label = App.GetWidget<Label>(Node)!;
            App.Localization.Bind(Show);
            App.Localization.Changed += _ => Changes++;
        }

        public void Collect()
        {
            Coins++;
            Show();
        }

        private void Show() => _label.Text = App.Localization.Plural("shop.coins", Coins);
    }

    [Fact]
    public void A_script_changes_the_language_and_what_is_on_screen_follows()
    {
        using var stage = new ForceStage();
        var counter = stage.Add("Coins", new() { Widget = new() });
        var title = stage.Add("Title", new() { Widget = new() { Kind = WidgetKind.Button, Text = "?", TextKey = "shop.title", TooltipKey = "shop.title" } });
        var sign = stage.Add("Sign", new() { WorldText = new() { Text = "?", TextKey = "shop.title" } });
        var script = stage.App.AddBehaviour<CoinCounter>(counter);
        stage.Run(0.05f);
        Assert.Equal(("1 coin", "Shop", "Shop"), Shown());

        script.Collect();
        stage.App.Localization.Language = "de";
        Assert.Equal(("2 Münzen", "Laden", "Laden"), Shown());
        Assert.Equal("Laden", stage.App.GetWidget<Button>(title)!.Tooltip);

        // A text changed while the game runs, and a node added afterwards.
        stage.App.Localization.Set("shop.title", "Kiosk");
        Assert.Equal("Kiosk", Shown().Item2);
        var later = stage.Add("Later", new() { Widget = new() { TextKey = "shop.title" } });
        stage.Run(0.05f);
        Assert.Equal("Kiosk", stage.App.GetWidget<Label>(later)!.Text);

        // The binding and the handler end with the script.
        var changes = script.Changes;
        stage.App.RemoveBehaviour(script);
        stage.App.Localization.Language = "pl";
        Assert.Equal(("2 Münzen", "Sklep", "Sklep"), Shown());
        Assert.Equal(changes, script.Changes);

        (string, string, string) Shown() => (stage.App.GetWidget<Label>(counter)!.Text, stage.App.GetWidget<Button>(title)!.Text, stage.Scene.WorldTexts.Single(text => text.Node == sign).Text);
    }

    [Fact]
    public void The_choice_of_the_player_is_kept_and_wins_over_the_project_and_the_computer()
    {
        var saved = new SaveSection([]);
        var project = new LocalizationSettings { Tables = ["shop.strings.csv"], StartLanguage = null };
        Assert.Equal("de", Start(project, "de-CH").Language);
        Assert.Equal("en", Start(project, "fr").Language);
        Assert.Equal("pl", Start(project with { StartLanguage = "pl" }, "de").Language);
        Start(project, "de").Language = "ar";
        Assert.Equal("ar", Start(project with { StartLanguage = "pl" }, "de").Language);
        // A build that repeats itself reads neither.
        var fixedRun = new Localization();
        fixedRun.Start(project, Open, null, null);
        Assert.Equal("en", fixedRun.Language);

        Localization Start(LocalizationSettings settings, string system)
        {
            var texts = new Localization();
            texts.Start(settings, Open, () => saved, system);
            return texts;
        }

        static Stream Open(string _) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Shop));
    }

    [Fact]
    public void The_settings_menu_offers_the_languages_and_speaks_the_one_chosen()
    {
        var texts = Game();
        texts.Set("settings.title", "Einstellungen", "de");
        var gui = new Gui(new MonospaceMetrics());
        using var input = new InputActions(new ScriptedInput(""));
        var options = new PlayerOptions();
        var menu = new SettingsMenu(gui, options, new GameWindow(new DetachedWindow(), null, null), null, input, localization: texts);
        menu.Open(SettingsMenu.Language);
        gui.Update(new(), new Vector2(1280, 720), 0);
        Assert.Contains(Widgets(gui.Modals[0]).OfType<SettingsRowView>(), view => view.Row.Key == "language.subtitles");
        var choice = Widgets(gui.Modals[0]).OfType<SettingsRowView>().Single(view => view.Row.Key == "language.language");
        Assert.Contains("Deutsch", Widgets(choice).OfType<Select>().Single().Options);

        texts.Language = "de";
        gui.Update(new(), new Vector2(1280, 720), 0);
        Assert.Contains(Widgets(gui.Modals[0]).OfType<Label>(), label => label.Text == "Einstellungen");
        menu.Close();

        static IEnumerable<Widget> Widgets(Widget root) => root.Children.SelectMany(Widgets).Prepend(root);
    }

    [Theory]
    [InlineData("shop.strings.csv")]
    [InlineData("shop.strings.json")]
    public void A_table_reads_back_what_it_wrote(string path)
    {
        var table = StringTable.ParseCsv(Shop);
        table.Set("shop.note", "en", "Two lines,\nand \"quotes\"; {{braces}}");
        table.AddRow("shop.empty");
        var copy = StringTable.Parse(path, table.Write(path));
        Assert.Equal(table.Languages, copy.Languages);
        Assert.Equal(Cells(table), Cells(copy));
        Assert.Equal("On the door", copy.Find("shop.title")[0].Comment);

        static IEnumerable<string> Cells(StringTable table) => table.Rows.SelectMany(row => table.Languages.Select(language => $"{row.Key}/{row.Plural}/{row.IsAsset}/{language}={row[language]}")).Order();
    }

    [Fact]
    public void Tables_from_other_programs_are_read_and_mistakes_are_told_with_their_line()
    {
        Assert.Equal("Ja; gern", StringTable.ParseCsv("\uFEFFkey;de\r\nyes;\"Ja; gern\"\r\n").Find("yes")[0]["de"]);
        Assert.Contains("Line 3", Error("key,en\na,1\na,2"));
        Assert.Contains("Line 2", Error("key,en\na,\"open"));
        Assert.Contains("Line 2", Error("key,en\na,1,2"));
        Assert.Contains("Line 1", Error("key,english language\na,1"));

        static string Error(string csv) => Assert.Throws<InvalidDataException>(() => StringTable.ParseCsv(csv)).Message;
    }

    [Fact]
    public void A_table_knows_what_each_language_lacks()
    {
        var table = StringTable.ParseCsv(Shop);
        Assert.Empty(table.Missing("en"));
        Assert.Equal(["shop.hello", "shop.sign"], table.Missing("pl").Select(entry => entry.Key));
        // Arabic has forms for none and for two, which the table does not.
        Assert.Contains(("shop.coins", PluralForm.Two), table.Missing("ar"));
    }

    [Theory]
    [InlineData("en", 1, PluralForm.One)]
    [InlineData("en", 0, PluralForm.Other)]
    [InlineData("en", 1.5, PluralForm.Other)]
    [InlineData("fr", 0, PluralForm.One)]
    [InlineData("fr", 1.5, PluralForm.One)]
    [InlineData("fr", 1000000, PluralForm.Many)]
    [InlineData("ja", 1, PluralForm.Other)]
    [InlineData("ru", 21, PluralForm.One)]
    [InlineData("ru", 11, PluralForm.Many)]
    [InlineData("ru", 3, PluralForm.Few)]
    [InlineData("ru", 1.5, PluralForm.Other)]
    [InlineData("pl", 21, PluralForm.Many)]
    [InlineData("cs", 4, PluralForm.Few)]
    [InlineData("cs", 1.5, PluralForm.Many)]
    [InlineData("sl", 102, PluralForm.Two)]
    [InlineData("lt", 11, PluralForm.Other)]
    [InlineData("lv", 0, PluralForm.Zero)]
    [InlineData("ro", 19, PluralForm.Few)]
    [InlineData("ar", 0, PluralForm.Zero)]
    [InlineData("ar", 103, PluralForm.Few)]
    [InlineData("ar", 111, PluralForm.Many)]
    [InlineData("ar", 100, PluralForm.Other)]
    [InlineData("pt-BR", 0, PluralForm.One)]
    [InlineData("pt-PT", 0, PluralForm.Other)]
    public void Numbers_take_the_plural_form_of_Unicode_CLDR(string language, double count, PluralForm form) => Assert.Equal(form, PluralRules.Of(language, count));

    [Fact]
    public void The_json_of_the_guide_is_a_table_and_other_shapes_are_mistakes()
    {
        var guide = File.ReadAllText(Path.Combine(WebPlayerApiTests.RepositoryRoot(), "docs", "LOCALIZATION.md"));
        var start = guide.IndexOf("```json", StringComparison.Ordinal) + 7;
        var table = StringTable.ParseJson(guide[start..guide.IndexOf("```", start, StringComparison.Ordinal)]);
        Assert.Equal("Spielen", table.Find("menu.play")[0]["de"]);

        table = StringTable.ParseJson("""
            { "languages": ["en"], "strings": {
                "coins": { "en": { "one": "{count} coin", "other": "{count} coins" } },
                "logo": { "asset": { "en": "logo.png" }, "comment": "Title screen" } } }
            """);
        Assert.Equal(("{count} coin", true, "Title screen"), (table.Find("coins")[0]["en"], table.Find("logo")[0].IsAsset, table.Find("logo")[0].Comment));
        Assert.Throws<InvalidDataException>(() => StringTable.ParseJson("""{ "languages": ["en"], "strings": "menu.play" }"""));
        Assert.Throws<InvalidDataException>(() => StringTable.ParseJson("""{ "languages": ["en"], "strings": { "menu.play": "Play" } }"""));
    }

    [Fact]
    public void Tables_that_come_later_bring_the_language_that_was_wanted()
    {
        var saved = new SaveSection([]);
        var texts = Started("de");
        Assert.Equal("en", texts.Language);
        texts.Add("shop", StringTable.ParseCsv(Shop));
        Assert.Equal("de", texts.Language);
        texts.Language = "pl";
        // A level takes its texts with it, and the next one brings others.
        texts.Remove("shop");
        texts.Add("cave", StringTable.ParseCsv("key,en,ar\ncave,Cave,كهف"));
        Assert.Equal("en", texts.Language);
        texts.Add("shop", StringTable.ParseCsv(Shop));
        Assert.Equal("pl", texts.Language);

        var next = Started("de");
        next.Add("shop", StringTable.ParseCsv(Shop));
        Assert.Equal("pl", next.Language);

        Localization Started(string system)
        {
            var started = new Localization();
            started.Start(null, null, () => saved, system);
            return started;
        }
    }

    [Fact]
    public void A_language_changes_in_a_settings_menu_that_a_game_restyled()
    {
        var texts = Game();
        var gui = new Gui(new MonospaceMetrics());
        using var input = new InputActions(new ScriptedInput(""));
        var menu = new SettingsMenu(gui, new PlayerOptions(), new GameWindow(new DetachedWindow(), null, null), null, input, localization: texts);
        menu.Built += dialog =>
        {
            dialog.Buttons.Clear();
            dialog.Buttons.Add(new Label("Own"));
        };
        menu.Open();
        texts.Language = "de";
        Assert.True(menu.IsOpen);
    }

    [Fact]
    public void A_label_keeps_a_text_of_another_writing_on_one_line()
    {
        var canvas = new Drawn();
        var gui = new Gui(new MonospaceMetrics());
        var latin = gui.Root.Add(new Label("Hello 世界 and all") { Width = 40 });
        var arabic = gui.Root.Add(new Label("متجر الأسلحة") { Width = 400 });
        gui.Update(new(), new Vector2(1280, 720), 0);
        gui.Draw(canvas);
        var (text, x, width) = canvas.Texts.Single(entry => entry.Text == latin.Text);
        Assert.Equal((latin.Bounds.X, float.PositiveInfinity), (x, width));
        (text, x, width) = canvas.Texts.Single(entry => entry.Text == arabic.Text);
        Assert.Equal(arabic.Bounds.Right, x + gui.MeasureText(text, gui.ActiveTheme.FontSize).X, 0.01f);
        Assert.Equal(float.PositiveInfinity, width);
    }

    private sealed class Drawn : IGuiCanvas
    {
        public IFontMetrics Font { get; } = new MonospaceMetrics();
        public List<(string Text, float X, float MaxWidth)> Texts { get; } = [];
        public void DrawRect(Vector2 position, Vector2 size, Vector4 color) { }
        public void DrawText(string text, Vector2 position, float size, Vector4 color, TextAlign align = TextAlign.Left, float maxWidth = float.PositiveInfinity) => Texts.Add((text, position.X, maxWidth));
        public void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null) { }
        public void PushClip(Vector2 position, Vector2 size) { }
        public void PopClip() { }
    }
}
