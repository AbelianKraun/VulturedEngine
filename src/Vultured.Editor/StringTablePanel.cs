using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string StringsWindow = "Strings";
    private const uint TextCapacity = 4096;

    private bool _stringsOpen;
    private string? _tableKey;
    private StringTable? _table;
    private OpenFile? _openTable;
    private string? _stringSearch = "";
    private bool _onlyMissing;
    private string? _stringKey;
    private string _newString = "", _stringName = "", _newLanguage = "", _tableFile = "";
    private bool _overwriteTableFile;
    /// <summary>The cell that is being typed in. Its text goes to the file when it is left or no longer drawn.</summary>
    private StringCell? _cell;
    private bool _cellHeld;
    /// <summary>Texts of cells that could not be written, since something else holds the file. They are tried again.</summary>
    private readonly List<StringCell> _waitingCells = [];
    private double _nextCellSave;
    /// <summary>What the grid shows of a table. An edit in the window changes the table in place, so it clears this.</summary>
    private (StringTable Table, string? Search, bool OnlyMissing, Dictionary<string, HashSet<(string, PluralForm?)>> Missing, StringRow[] Rows, int Keys)? _stringGrid;

    /// <summary>The language the scene view, the GUI layout and Play show, or null for the one the game starts in.</summary>
    private string? _previewLanguage;
    private readonly Localization _previewTexts = new();
    private int _previewTextsVersion;
    private (DateTime Settings, string? Language, string Tables)? _previewTextsSource;
    private double _nextTextsCheck;

    /// <summary>Reads the string tables again when they, the project's settings or the preview language changed.</summary>
    private void UpdatePreviewTexts()
    {
        if (_previewTextsSource is { } current && current.Language == _previewLanguage && Time.UnscaledTotal < _nextTextsCheck) return;
        _nextTextsCheck = Time.UnscaledTotal + .5;
        var settings = _project.Settings;
        var localization = _project.ReadLocalization(settings, _previewLanguage);
        var source = (_project.SettingsStamp, _previewLanguage, string.Join('\n', (localization?.Tables ?? [])
            .Select(key => $"{key}:{(_assets.Has(key) ? File.GetLastWriteTimeUtc(_assets.TextureFile(key)).Ticks : 0)}")));
        if (source == _previewTextsSource) return;
        _previewTextsSource = source;
        // While the game plays, the fonts are those of its own session.
        if (_play is null) FontFallbacks.Shared.Start(localization?.Fonts, _assets.Open);
        _previewTexts.Start(localization, _assets.Open, null, null);
        ShowLanguageNames(_previewTexts.Languages);
        _previewTextsVersion++;
    }

    /// <summary>Makes the names of languages, which are in their own writing, readable in the editor's text.</summary>
    private void ShowLanguageNames(IEnumerable<string> languages)
    {
        if (EditorFonts.Include(string.Concat(languages.Select(StringProblems.LanguageLabel)))) Ui.ReloadFonts();
    }

    private void DrawStrings()
    {
        _cellHeld = false;
        DrawStringsWindow();
        if (!_cellHeld) Try(CommitStringCell);
        if (_waitingCells.Count > 0 && Time.UnscaledTotal >= _nextCellSave) Try(SaveWaitingCells);
    }

    /// <summary>Writes the text of the cell that was typed in.</summary>
    private void CommitStringCell()
    {
        if (_cell is not { } cell) return;
        _cell = null;
        _waitingCells.RemoveAll(waiting => waiting with { Text = cell.Text } == cell);
        SaveStringCell(cell);
    }

    private void SaveWaitingCells()
    {
        StringCell[] cells = [.. _waitingCells];
        _waitingCells.Clear();
        foreach (var cell in cells) SaveStringCell(cell);
    }

    private void SaveStringCell(StringCell cell)
    {
        try
        {
            using var locked = _project.Lock();
            // Something else may have written the file since the window read it.
            var table = _assets.ReadStringTable(cell.Table);
            if (!StringTableEditing.Apply(table, cell)) return;
            _assets.WriteStringTable(cell.Table, table, overwrite: true);
            _table = null;
            _scanProject = true;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
        {
            Report(error.Message, error: true);
            if (error is not (IOException or UnauthorizedAccessException) || !_assets.Has(cell.Table)) return;
            _waitingCells.Add(cell);
            _nextCellSave = Time.UnscaledTotal + 1;
        }
    }

    private void DrawStringsWindow()
    {
        if (!_stringsOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(900, 360) * Scale, ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(StringsWindow, ref _stringsOpen)) Try(DrawStringsContent);
        EditorWidgets.EndPanel();
    }

    private void OpenStrings(string key)
    {
        _stringsOpen = true;
        _tableKey = key;
        (_table, _openTable, _stringKey) = (null, null, null);
        ImGui.SetWindowFocus(StringsWindow);
    }

    private void DrawStringsContent()
    {
        var tables = _assetFiles.Where(ProjectAssets.IsStringTable).ToArray();
        if (tables.Length == 0)
        {
            EditorWidgets.EmptyState("The project has no string table. Create one in Assets with New, String table.");
            return;
        }
        if (_tableKey is null || !tables.Contains(_tableKey)) (_tableKey, _table, _openTable) = (tables[0], null, null);
        _openTable ??= new(_assets.TextureFile(_tableKey));
        var table = _openTable.Read(_table, () => _assets.ReadStringTable(_tableKey));
        if (table is null || _openTable.Error is not null)
        {
            // What was read before is older than the file, so it must not be shown for editing.
            _table = null;
            DrawTablePicker(tables);
            EditorWidgets.ErrorText($"{_tableKey} cannot be read. {_openTable.Error}");
            return;
        }
        if (!ReferenceEquals(table, _table) && EditorFonts.Include(table.Write(_tableKey))) Ui.ReloadFonts();
        _table = table;
        ShowLanguageNames(table.Languages);

        DrawTablePicker(tables);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(150 * Scale);
        DrawPreviewLanguage(table);
        ImGui.SameLine();
        EditorWidgets.Toggle("Only missing", ref _onlyMissing);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Upload, "Import and export")) ImGui.OpenPopup("##stringFiles");
        DrawStringFiles(table);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Globe, "Languages")) ImGui.OpenPopup("##languages");
        DrawLanguages(table);
        ImGui.SameLine();
        var search = _stringSearch ?? "";
        if (EditorWidgets.Search("##stringSearch", "Search keys and texts", ref search, 128, out _)) _stringSearch = search;

        var details = _stringKey is { } selected && table.Find(selected).Count > 0 ? 60 * Scale : 34 * Scale;
        DrawStringGrid(table, MathF.Max(60 * Scale, ImGui.GetContentRegionAvail().Y - details));
        DrawStringDetails(table);
    }

    private void DrawTablePicker(string[] tables)
    {
        ImGui.SetNextItemWidth(170 * Scale);
        if (!EditorWidgets.BeginCombo("##table", Path.GetFileName(_tableKey!))) return;
        foreach (var key in tables)
            if (EditorWidgets.SelectionRow(key, key == _tableKey)) (_tableKey, _table, _openTable, _stringKey) = (key, null, null, null);
        ImGui.EndCombo();
    }

    private void DrawPreviewLanguage(StringTable table)
    {
        if (!EditorWidgets.BeginCombo("##preview", _previewLanguage is { } shown ? $"Preview: {shown}" : "Preview: as the game starts")) return;
        if (EditorWidgets.SelectionRow("As the game starts", _previewLanguage is null)) Show(null);
        foreach (var language in _previewTexts.Languages.Union(table.Languages, StringComparer.OrdinalIgnoreCase).Append(Localization.Pseudo))
            if (EditorWidgets.SelectionRow(StringProblems.LanguageLabel(language), language == _previewLanguage)) Show(language);
        ImGui.EndCombo();

        void Show(string? language)
        {
            _previewLanguage = language;
            if (language is not null && _play is { } play && play.Localization.Match(language) is { } match) play.Localization.Language = match;
        }
    }

    private void DrawStringGrid(StringTable table, float height)
    {
        if (_stringGrid is not { } grid || grid.Table != table || grid.Search != _stringSearch || grid.OnlyMissing != _onlyMissing)
        {
            var lacks = table.Languages.ToDictionary(language => language, language => table.Missing(language).ToHashSet());
            var shown = table.Rows.Where(row => EditorTools.MatchesText(table, row, _stringSearch)
                && (!_onlyMissing || lacks.Values.Any(entries => entries.Contains((row.Key, row.Plural))))).ToArray();
            _stringGrid = grid = (table, _stringSearch, _onlyMissing, lacks, shown, shown.Select(row => row.Key).Distinct().Count());
        }
        var (missing, rows) = (grid.Missing, grid.Rows);
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV;
        // The key identifies the widths of the columns, which change with the languages.
        if (!ImGui.BeginTable($"##strings{table.Languages.Count}", table.Languages.Count + 1, flags, new(0, height))) return;
        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("Key", ImGuiTableColumnFlags.WidthFixed, 190 * Scale);
        foreach (var language in table.Languages) ImGui.TableSetupColumn(language, ImGuiTableColumnFlags.WidthFixed, 230 * Scale);
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableNextColumn();
        ImGui.TableHeader($"Key ({grid.Keys})");
        foreach (var language in table.Languages)
        {
            ImGui.TableNextColumn();
            var lacking = missing[language].Count;
            ImGui.TableHeader(lacking == 0 ? StringProblems.LanguageLabel(language) : $"{StringProblems.LanguageLabel(language)}: {lacking} missing");
        }

        var rowHeight = ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2;
        // Only the rows in view are drawn, since a game can have thousands.
        var first = Math.Clamp((int)(ImGui.GetScrollY() / rowHeight) - 1, 0, rows.Length);
        var last = Math.Min(rows.Length, first + (int)(height / rowHeight) + 3);
        Spacer(first);
        for (var index = first; index < last; index++) DrawStringRow(table, rows[index], missing, rowHeight);
        Spacer(rows.Length - last);
        ImGui.EndTable();

        void Spacer(int count)
        {
            if (count > 0) ImGui.TableNextRow(ImGuiTableRowFlags.None, count * rowHeight);
        }
    }

    private void DrawStringRow(StringTable table, StringRow row, Dictionary<string, HashSet<(string, PluralForm?)>> missing, float height)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, height);
        ImGui.PushID($"{row.Key}\n{row.Plural}");
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        if (EditorWidgets.SelectionRow(row.Plural is { } plural ? $"{row.Key}  · {plural.ToString().ToLowerInvariant()}" : row.Key, row.Key == _stringKey)) SelectString(row.Key);
        if (row.Comment is { } comment) EditorWidgets.SetItemTooltip(comment);
        foreach (var language in table.Languages)
        {
            ImGui.TableNextColumn();
            if (!StringTableEditing.Needs(row, language) && row[language] is null)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Muted, "not used");
                continue;
            }
            if (missing[language].Contains((row.Key, row.Plural))) ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(EditorPalette.Warning with { W = .22f }));
            DrawStringCell(row, language);
        }
        ImGui.PopID();
    }

    private void DrawStringCell(StringRow row, string language)
    {
        var editing = _cell?.Is(_tableKey!, row, language) == true;
        var waiting = _waitingCells.Find(cell => cell.Is(_tableKey!, row, language));
        var text = editing ? _cell!.Text : waiting?.Text ?? StringTableEditing.ToLine(row[language] ?? "");
        ImGui.SetNextItemWidth(-1);
        if (EditorWidgets.InputTextWithHint($"##{language}", row.IsAsset ? "Asset path" : "Missing", ref text, TextCapacity))
        {
            _cell = new(_tableKey!, row.Key, row.Plural, language, text);
            editing = true;
            if (EditorFonts.Include(text)) Ui.ReloadFonts();
        }
        if (ImGui.IsItemActivated()) SelectString(row.Key);
        if (row.IsAsset && DropAsset() is { } dropped) EditStrings(() => row[language] = dropped);
        if (editing) HoldStringCell();
    }

    /// <summary>Keeps the text of the cell just drawn until the cell is left. Escape gives it up.</summary>
    private void HoldStringCell()
    {
        _cellHeld = !ImGui.IsItemDeactivated();
        if (!_cellHeld && ImGui.IsKeyPressed(ImGuiKey.Escape)) _cell = null;
    }

    private unsafe string? DropAsset()
    {
        if (_draggedAsset is not { } key || !ImGui.BeginDragDropTarget()) return null;
        var payload = ImGui.AcceptDragDropPayload(AssetPayload);
        ImGui.EndDragDropTarget();
        return payload.NativePtr != null ? key : null;
    }

    private void DrawStringDetails(StringTable table)
    {
        if (_stringKey is not { } key || table.Find(key) is not { Count: > 0 } rows)
        {
            ImGui.SetNextItemWidth(260 * Scale);
            EditorWidgets.InputTextWithHint("##newString", "New key, such as menu.play", ref _newString, 256);
            ImGui.SameLine();
            var name = _newString.Trim();
            if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add text", enabled: name.Length > 0)) AddString(isAsset: false);
            ImGui.SameLine();
            if (EditorWidgets.Toolbar(EditorIcon.Image, "Add asset", enabled: name.Length > 0)) AddString(isAsset: true);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("A picture, sound or other asset for each language, for Image key and App.Localization.Asset.");
            return;

            void AddString(bool isAsset) => EditStrings(() =>
            {
                table.AddRow(name, isAsset: isAsset);
                SelectString(name);
                (_newString, _stringSearch) = ("", "");
            });
        }

        ImGui.SetNextItemWidth(260 * Scale);
        EditorWidgets.InputTextWithHint("##name", "Key", ref _stringName, 256);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Type, "Rename", enabled: _stringName.Trim() != key)) EditStrings(() =>
        {
            table.Rename(key, _stringName.Trim());
            _stringKey = _stringName.Trim();
        });
        ImGui.SameLine();
        if (!rows[0].IsAsset)
        {
            var plural = rows[0].Plural is not null;
            if (EditorWidgets.Toggle("Plural forms", ref plural)) EditStrings(() =>
            {
                if (plural) StringTableEditing.MakePlural(table, key);
                else StringTableEditing.MakeSingle(table, key);
            });
            ImGui.SetItemTooltip("A text for each form of a number, chosen by the argument count. Turning it off keeps only the form other.");
            ImGui.SameLine();
        }
        if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Remove", EditorTone.Danger)) EditStrings(() =>
        {
            table.Remove(key);
            _stringKey = null;
        });
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.X, "Close")) _stringKey = null;
        ImGui.SameLine();
        var typed = _cell?.Is(_tableKey!, rows[0], "") == true;
        var comment = typed ? _cell!.Text : _waitingCells.Find(cell => cell.Is(_tableKey!, rows[0], ""))?.Text ?? rows[0].Comment ?? "";
        ImGui.SetNextItemWidth(-1);
        if (EditorWidgets.InputTextWithHint("##comment", "Note for translators", ref comment, 1024))
        {
            _cell = new(_tableKey!, key, rows[0].Plural, "", comment);
            typed = true;
        }
        if (typed) HoldStringCell();
        // The grid shows a text on one line and as it is stored; this is how the game shows it.
        var language = _previewLanguage is { } wanted && table.HasLanguage(wanted) ? wanted : table.Languages.FirstOrDefault();
        if (language is not null && rows[^1][language] is { } shown && !rows[0].IsAsset) EditorWidgets.WrappedText($"{language}: {shown}");
    }

    private void SelectString(string key) => (_stringKey, _stringName) = (key, key);

    private void DrawLanguages(StringTable table)
    {
        if (!ImGui.BeginPopup("##languages")) return;
        string? removed = null;
        foreach (var language in table.Languages)
        {
            ImGui.PushID(language);
            if (EditorWidgets.IconButton(EditorIcon.Trash2, $"Remove {language} with its texts")) removed = language;
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(StringProblems.LanguageLabel(language));
            ImGui.PopID();
        }
        if (removed is not null) EditStrings(() => table.RemoveLanguage(removed));
        ImGui.SetNextItemWidth(160 * Scale);
        EditorWidgets.InputTextWithHint("##newLanguage", "Code, such as pt-BR", ref _newLanguage, 32);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add language", enabled: _newLanguage.Trim().Length > 0)) EditStrings(() =>
        {
            table.AddLanguage(_newLanguage.Trim());
            _newLanguage = "";
        });
        ImGui.EndPopup();
    }

    private void DrawStringFiles(StringTable table)
    {
        if (!ImGui.BeginPopup("##stringFiles")) return;
        ImGui.SetNextItemWidth(420 * Scale);
        EditorWidgets.InputTextWithHint("##tableFile", "Path of a .csv or .json file", ref _tableFile, 1024);
        var valid = _tableFile.Trim().Length > 0;
        if (EditorWidgets.Toolbar(EditorIcon.Download, "Import", enabled: valid)) EditStrings(() =>
        {
            var path = ProjectFilePath();
            var source = StringTable.Parse(EditorTools.TableFile(path), File.ReadAllText(path));
            var changed = StringTableEditing.Merge(table, source);
            Report($"Imported {changed} texts from {Path.GetFileName(path)}");
            if (EditorFonts.Include(source.ToCsv())) Ui.ReloadFonts();
            ImGui.CloseCurrentPopup();
        });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Adds the texts of the file and replaces those that differ. Empty cells change nothing.");
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Upload, "Export", enabled: valid)) Try(() =>
        {
            var path = ProjectFilePath();
            EditorTools.ExportStrings(table, path, _overwriteTableFile);
            Report($"Exported {table.Keys.Count()} strings to {path}");
            ImGui.CloseCurrentPopup();
        });
        ImGui.SameLine();
        EditorWidgets.CheckProperty("Replace existing file", ref _overwriteTableFile);
        ImGui.EndPopup();

        string ProjectFilePath() => Path.GetFullPath(_tableFile.Trim().Trim('"'), _project.PathOnDisk);
    }

    /// <summary>Changes the table shown and writes it. When that fails, the file's content is read again.</summary>
    private void EditStrings(Action edit)
    {
        _stringGrid = null;
        try
        {
            edit();
            using (_project.Lock()) _assets.WriteStringTable(_tableKey!, _table!, overwrite: true);
            _openTable!.Written();
            _scanProject = true;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _table = null;
            Report(error.Message, error: true);
        }
    }

    // Settings of the project

    private LocalizationSettings _localizationDraft = new();

    /// <summary>The languages and fonts the game starts with. Saved with the other project settings.</summary>
    private void DrawLocalizationSettings()
    {
        if (!EditorWidgets.SectionCard(EditorIcon.Globe, "Localization")) return;
        var draft = _localizationDraft;
        var tables = _assetFiles.Where(ProjectAssets.IsStringTable).ToArray();
        EditorWidgets.WrappedText(tables.Length == 0 ? "Create a string table in Assets for the texts of App.Localization and the Text key of components."
            : "App.Localization reads these string tables. Of two with the same key the later one wins.");
        var all = draft.Tables is null;
        if (EditorWidgets.CheckProperty("Every string table", ref all)) draft = draft with { Tables = all ? null : tables };
        if (draft.Tables is { } chosen) draft = draft with { Tables = EditList("table", "Add string table", chosen, tables) };
        draft = draft with
        {
            SourceLanguage = LanguagePicker("Source language", "First column", draft.SourceLanguage),
            StartLanguage = LanguagePicker("Start language", "The computer's", draft.StartLanguage),
        };
        ImGui.TextWrapped("Fonts for characters the game's own font lacks, before those of the system. The browser has none of its own.");
        _localizationDraft = draft with { Fonts = EditList("font", "Add font", draft.Fonts, _assetFiles.Where(ProjectAssets.IsFont)) };

        string? LanguagePicker(string label, string automatic, string? value)
        {
            if (!EditorWidgets.BeginCombo(label, value is null ? automatic : StringProblems.LanguageLabel(value))) return value;
            if (EditorWidgets.SelectionRow(automatic, value is null)) value = null;
            foreach (var language in _previewTexts.Languages)
                if (EditorWidgets.SelectionRow(StringProblems.LanguageLabel(language), language == value)) value = language;
            ImGui.EndCombo();
            return value;
        }

        string[] EditList(string id, string add, string[] items, IEnumerable<string> available)
        {
            for (var index = 0; index < items.Length; index++)
            {
                ImGui.PushID($"{id}{index}");
                var up = EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up", index > 0);
                ImGui.SameLine();
                var remove = EditorWidgets.IconButton(EditorIcon.Trash2, "Remove");
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(items[index]);
                ImGui.PopID();
                if (remove) return [.. items.Where((_, other) => other != index)];
                if (up) return [.. items[..(index - 1)], items[index], items[index - 1], .. items[(index + 1)..]];
            }
            string? added = null;
            return PickAsset(add, "Choose", ref added, available.Except(items)) && added is not null ? [.. items, added] : items;
        }
    }
}
