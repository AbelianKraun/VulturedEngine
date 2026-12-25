# Languages and fonts

String tables hold the texts of a game in every language. `App.Localization` looks them up, and what is on screen follows when the player picks another language. Text in Greek, Cyrillic, Chinese, Japanese, Korean, Hebrew or Arabic needs no setup beyond a font that has the characters.

## Make a string table

In the **Assets** tab, choose **New → String table**, then **Edit strings** or a double-click on the file. The **Strings** window has a row for each key and a column for each language. The file is a `.strings.csv`, or a `.strings.json` if you name it so:

```csv
key,plural,type,comment,en,de,pl
menu.play,,,Main menu,Play,Spielen,Graj
hello,,,,"Hello, {name}!","Hallo, {name}!","Cześć, {name}!"
coins,one,,,{count} coin,{count} Münze,{count} moneta
coins,few,,,,,{count} monety
coins,many,,,,,{count} monet
coins,other,,,{count} coins,{count} Münzen,{count} monety
stop,,asset,,signs/stop.png,,signs/stop-pl.png
```

Only `key` and one language are required. Separate the cells with commas, semicolons or tabs. The JSON form has the same content:

```json
{
  "languages": ["en", "de"],
  "strings": {
    "menu.play": { "en": "Play", "de": "Spielen" }
  }
}
```

A key with a comment or assets has them in an object of its own: `"menu.logo": { "asset": { "en": "logo.png" }, "comment": "Title screen" }`. The editor writes the strings as a list of such objects, each with its `key`.

A language is a code such as `en`, `pt-BR` or `zh-Hans`. A missing text comes from the language without its region, then from the language the game is written in, which is the first column unless the project says otherwise. A key that is nowhere shows as itself and is logged once.

- `{name}` is an argument from the script. `{price:0.00}` gives it a [.NET format](https://learn.microsoft.com/en-us/dotnet/standard/base-types/formatting-types), written as the language writes numbers. `{{` and `}}` are braces.
- A key with plural forms takes the one for the argument `count`. Which forms a language has comes from Unicode CLDR: English has *one* and *other*, Polish also *few* and *many*, Arabic six, Japanese only *other*. The editor asks for exactly the forms each language needs.

## Show texts

A **UI widget** has **Text key**, **Tooltip key**, **Placeholder key** and **Image key**, and a **World text** has **Text key**. The text of the key takes the place of the one in the component and follows the language without a script.

A script shows texts with numbers and names:

```csharp
public sealed class Purse : Behaviour
{
    public int Coins = 1;

    public override void Start()
    {
        var label = App.GetWidget<Label>(Node)!;
        App.Localization.Bind(() => label.Text = App.Localization.Plural("coins", Coins));
    }
}
```

`Bind` runs the action now and after every change of the language, until the behaviour ends.

| Member of `App.Localization` | What it does |
| --- | --- |
| `Text(key, ("name", value), …)` | The text in the language of the game |
| `Plural(key, count, …)` | The same with the plural form for `count` |
| `Asset(key)` | The path of the picture or sound for the language, for `App.LoadTexture` or `App.PlaySoundEffect` |
| `Has(key)` | Whether a table has the key |
| `Language` | The language in use. Set it to change it. The choice is kept in `App.Settings` |
| `Languages`, `SourceLanguage`, `NameOf(code)` | The languages of the tables, the one the game is written in, and a language's name in itself |
| `Culture`, `IsRightToLeft` | How the language writes numbers and dates, and in which direction it runs |
| `Changed`, `Bind(action)` | An event after each change, and an action that runs now and after each change |
| `Add(name, table)`, `Remove(name)`, `Tables` | Tables from a script, such as those of a downloaded level: `StringTable.ParseCsv(text)`. A later table wins |
| `Set(key, text, language, plural)` | One text changed while the game runs. Null takes the change back |

A new player starts in the language of the computer when the game has it. A saved choice wins, and **Start language** in the project replaces the computer's.

### The settings menu

The [settings menu](PLAYER_SETTINGS.md) has a **Language and subtitles** page, with a **Language** row when the tables have more than one language. To translate the menu itself, add keys to a table: `settings.title`, `settings.reset` and `settings.close`, `settings.section.Display` for a page, and for a row its key, such as `settings.language.language`, with `.hint`, `.button`, or `.0`, `.1` and so on for its choices. What has no key stays in English.

## Work in the editor

The **Strings** window (**Edit strings** on a table, or the **View** menu) highlights what is missing. It searches keys, texts and comments, shows only the keys a language lacks, and turns a text into plural forms and back. **Preview** chooses the language that the scene view, the GUI editor and Play show. *Pseudo* is a made-up language with accents, in brackets and a third longer. It shows texts that are not in a table or do not fit before there is a translation.

**Export** writes a CSV for a translator, which spreadsheets open. **Import** adds the languages, keys and texts of a file. Empty cells change nothing, and keys that only the table has stay.

While another program holds the table, a text that you typed stays in its cell and is written as soon as the file is free.

The [Problems list](EDITOR.md#find-and-fix-problems) names missing translations, keys in components and scripts that no table has, arguments that the source text does not have, assets that do not exist and tables that cannot be read.

**Project → Localization** sets the tables, the source and start language and the fonts. An export carries the tables, the assets they name in every language and the fonts.

| Command | What it does |
| --- | --- |
| `strings_list`, `strings_read` | Tables with what they lack, and their rows |
| `strings_create`, `strings_set`, `strings_rename`, `strings_remove`, `strings_language` | Edit a table |
| `strings_import`, `strings_export` | Exchange files with translators |
| `project_localization_set` | The settings of the project |
| `render_capture` with `"language":"de"` | A picture of a scene in a language. `play` and `edit` take `--language de` |

## Fonts

The engine draws a character with the main font. When that lacks it, it asks the fonts of the project in their order, and then those of the operating system. The GUI, Canvas2D, World canvases, world text and the editor share the list. Characters outside basic Latin and Western European letters are drawn into textures when a text first shows them, and textures that nothing used lately are emptied when space runs out. A character that no font has shows as a question mark.

Players' computers differ, so ship a font for the languages you offer: add a `.ttf`, `.otf` or `.ttc` to the project and to **Project → Localization → Fonts**. Check that its licence allows it. From a script, `App.AddFont("fonts/noto-jp.ttf")` adds one, and `App.Fonts` has `Add`, `Remove`, `Clear`, `Names` and `Find(text)`. `App.Fonts.UseSystemFonts = false` shows what a player without those fonts sees.

### What is supported

| Writing | State |
| --- | --- |
| Latin with all accents, Greek, Cyrillic, Armenian, Georgian | Yes. Accents typed as separate characters join their letter, or sit above or below it |
| Chinese, Japanese, Korean | Yes, in rows. Lines break between characters, and not before a closing mark |
| Hebrew | Yes, from right to left |
| Arabic, Persian, Urdu | Letters join through the presentation forms of Unicode, with the lam-alef ligatures. A font without those forms shows separate letters. No calligraphic ligatures or kerned joins, so Urdu shows in the Naskh style |
| Thai, Lao | Characters show, but lines break only at spaces and stacked marks can overlap |
| Hindi and the other Indic scripts, Khmer, Burmese, Tibetan, Mongolian, Syriac, N'Ko | No. They need glyph substitution from the font, which the engine does not read |
| Emoji | In one colour, when a font has them. Sequences of several characters show as their parts |
| Vertical text | No |

Lines with both directions follow the Unicode Bidirectional Algorithm for letters, numbers, punctuation and mirrored brackets. The invisible control characters for embeddings, overrides and isolates have no effect, and a pair of brackets is not treated as a unit. The first letter decides the direction of a paragraph. A paragraph from right to left starts at the right edge.

The caret and the selection of a text field follow the direction too. In the editor's own cells, Hebrew and Arabic letters stand in the order they are stored and do not join; the scene view shows them as the player will see them.

## In the browser

Tables, keys, plural forms, the settings row and every script call work as on desktop. Two things differ:

- A page has no fonts of the operating system. Without a font of the project it has Latin, Greek and Cyrillic. Everything else needs one, and Chinese, Japanese and Korean fonts are several MB, so ship a subset.
- Numbers and dates are written as in English, because the player does not carry the data of other cultures. Plural forms are not affected.

## Example

In the Sandbox `ui` scene, **6** looks at a ticket board and then goes on to the next of six languages, and **7** buys a ticket. The script is [LanguageStation.cs](../samples/Sandbox/Scenes/LanguageStation.cs), the table [station.strings.csv](../samples/Sandbox/Assets/Languages/station.strings.csv).
