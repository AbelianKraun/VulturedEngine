using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>What the Asset tab edits of a file, beside what the file held when it was read. Nothing reaches the file before Save.</summary>
/// <param name="text">The content that Save would write. Two drafts with one text are the same.</param>
internal sealed class AssetDraft<T>(Func<T, string> text) where T : class
{
    private string? _saved;
    private T? _written;
    private string? _text;
    private string? _checked;
    private string? _problem;
    /// <summary>Begins the text of a draft that the file cannot hold, such as an infinite number. The reason follows.</summary>
    private const string Unwritable = "\0";

    public T? Value { get; set; }

    /// <summary>Whether the draft differs from the file it was read from.</summary>
    public bool Edited => Value is { } value && Text(value) != _saved;

    /// <summary>Whether the file changed since the draft was read and edited. Saving would undo that change.</summary>
    public bool ChangedOnDisk { get; private set; }

    /// <summary>Shows what the file holds and forgets the edits.</summary>
    public void Open(T? saved)
    {
        Value = saved;
        ChangedOnDisk = false;
        _saved = saved is null ? null : text(saved);
    }

    /// <summary>The editor wrote a part of the draft to the file. The rest of the draft stays an edit.</summary>
    public void Rebase(T saved)
    {
        if (!ChangedOnDisk) _saved = text(saved);
    }

    /// <summary>Takes over a file that changed, unless the draft has edits of its own.</summary>
    public void Follow(T disk)
    {
        var now = text(disk);
        if (now == _saved) ChangedOnDisk = false;
        else if (!Edited || Text(Value!) == now) Open(disk);
        else ChangedOnDisk = true;
    }

    /// <summary>What <paramref name="validate"/> refuses in the draft, or null.</summary>
    public string? Problem(Action<T> validate)
    {
        var now = Text(Value!);
        var writable = !now.StartsWith(Unwritable, StringComparison.Ordinal);
        if (writable && now == _checked) return _problem;
        (_checked, _problem) = (now, writable ? null : now[Unwritable.Length..]);
        try { validate(Value!); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException) { _problem = error.Message; }
        return _problem;
    }

    private string Text(T value)
    {
        // A record that equals the last one reads the same; a JSON document changes in place.
        if (value is not JsonNode && value.Equals(_written)) return _text!;
        _written = value;
        try { _text = text(value); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or InvalidOperationException) { _text = Unwritable + error.Message; }
        return _text;
    }
}

internal sealed partial class EditorApp
{
    private readonly AssetDraft<AssetImportSettings> _import = new(ImportText);
    private readonly AssetDraft<JsonObject> _material = new(static material => ProjectAssets.MaterialDocument(ProjectAssets.ParseMaterial(material)).ToJsonString());
    private readonly AssetDraft<InputActionMap> _inputMap = new(static map => map.ToJson());
    private readonly AssetDraft<SpriteAtlas> _atlas = new(static atlas => JsonSerializer.Serialize(atlas, SpriteAtlas.Json));
    private readonly AssetDraft<Tileset> _tileset = new(static tileset => tileset.ToJson());
    private readonly AssetDraft<SurfaceType> _surfaceType = new(static type => type.ToJson());
    private readonly AssetDraft<WeatherProfile> _weatherProfile = new(static profile => profile.ToJson());

    private AssetImportSettings? _importDraft { get => _import.Value; set => _import.Value = value; }
    private JsonObject? _materialDraft { get => _material.Value; set => _material.Value = value; }
    private InputActionMap? _inputMapDraft { get => _inputMap.Value; set => _inputMap.Value = value; }
    private SpriteAtlas? _atlasDraft { get => _atlas.Value; set => _atlas.Value = value; }
    private Tileset? _tilesetDraft { get => _tileset.Value; set => _tileset.Value = value; }
    private SurfaceType? _surfaceTypeDraft { get => _surfaceType.Value; set => _surfaceType.Value = value; }
    private WeatherProfile? _weatherProfileDraft { get => _weatherProfile.Value; set => _weatherProfile.Value = value; }

    /// <summary>Why the selected asset cannot be shown, or null.</summary>
    private string? _assetProblem;

    /// <summary>The settings the Asset tab edits. The others change elsewhere, and Save keeps what the file has then.</summary>
    internal static string ImportText(AssetImportSettings settings) => JsonSerializer.Serialize(settings with { Events = null, Source = null }, Workspace.Json);

    private void CloseDrafts()
    {
        _import.Open(null);
        _material.Open(null);
        _inputMap.Open(null);
        _atlas.Open(null);
        _tileset.Open(null);
        _surfaceType.Open(null);
        _weatherProfile.Open(null);
        _regionText = null;
    }

    /// <summary>Reads the selected asset for the Asset tab. One that cannot be read stays selected and shows why.</summary>
    private void OpenDrafts(string key)
    {
        CloseDrafts();
        _assetProblem = null;
        try
        {
            if (ProjectAssets.IsMaterial(key))
            {
                var material = ProjectAssets.DescribeMaterial(_assets.ReadMaterial(key, out var broken));
                // The running game shows what was changed since it started, and the next edit begins there.
                if (_play is not null && _tunedMaterials.TryGetValue(key, out var tuned)) material = tuned.DeepClone().AsObject();
                _material.Open(material);
                if (broken is not null) Report($"{broken} Choose another parent.", error: true);
            }
            if (ProjectAssets.IsInputMap(key)) _inputMap.Open(_assets.ReadInputMap(key));
            if (ProjectAssets.IsAtlas(key)) _atlas.Open(_assets.ReadAtlas(key));
            if (ProjectAssets.IsTileset(key)) _tileset.Open(_assets.ReadTileset(key));
            if (ProjectAssets.IsSurfaceType(key)) _surfaceType.Open(_assets.ReadSurfaceType(key));
            if (ProjectAssets.IsWeatherProfile(key)) _weatherProfile.Open(_assets.ReadWeatherProfile(key));
            if (ProjectAssets.CanImport(key)) _import.Open(_assets.ImportSettings(key));
            _reimportSource = _importDraft?.Source ?? "";
            _selectedAssetGuid = _assets.Metadata(key).Guid;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CloseDrafts();
            _assetProblem = error.GetBaseException().Message;
            Report(_assetProblem, error: true);
        }
    }

    /// <summary>Shows the selected asset as its files are now, unless the tab holds edits of it.</summary>
    private void FollowSelectedAsset()
    {
        if (_selectedAsset is not { } key) return;
        try
        {
            if (_assetProblem is not null) OpenDrafts(key);
            if (_importDraft is not null) _import.Follow(_assets.ImportSettings(key));
            if (_materialDraft is not null)
            {
                var saved = ProjectAssets.DescribeMaterial(_assets.ReadMaterial(key, out _));
                // An instance shows new values of its parent though its own file is the same.
                if (_material.Edited) _material.Follow(saved);
                else _material.Open(saved);
            }
            if (_inputMapDraft is not null) _inputMap.Follow(_assets.ReadInputMap(key));
            if (_atlasDraft is not null) _atlas.Follow(_assets.ReadAtlas(key));
            if (_tilesetDraft is not null) _tileset.Follow(_assets.ReadTileset(key));
            if (_surfaceTypeDraft is not null) _surfaceType.Follow(_assets.ReadSurfaceType(key));
            if (_weatherProfileDraft is not null) _weatherProfile.Follow(_assets.ReadWeatherProfile(key));
            if (!_import.Edited) _regionText = null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Edits are worth more than the message about a file that is broken for now.
            if (_import.Edited || _material.Edited || _inputMap.Edited || _atlas.Edited || _tileset.Edited || _surfaceType.Edited || _weatherProfile.Edited)
                Report(error.GetBaseException().Message, error: true);
            else OpenDrafts(key);
        }
    }

    /// <summary>The end of an asset's settings: what is wrong with the draft, and the button that writes it.</summary>
    private void DrawSaveDraft<T>(string label, string key, AssetDraft<T> draft, Action<T> validate, Func<T> read, Action<T> write, Func<string>? saved = null) where T : class
    {
        if (draft.Value is null) return;
        if (draft.ChangedOnDisk)
        {
            EditorWidgets.ErrorText($"{Path.GetFileName(key)} changed on disk. Reload it to use the external version.");
            if (EditorWidgets.Action("Reload")) Try(() => draft.Open(read()));
        }
        var problem = draft.Value is null ? null : draft.Problem(validate);
        if (problem is not null) EditorWidgets.ErrorText(problem);
        ImGui.BeginDisabled(problem is not null || draft.ChangedOnDisk || !draft.Edited);
        if (EditorWidgets.Action(label, EditorTone.Primary)) Try(() =>
        {
            // The file may have changed a moment ago.
            draft.Follow(read());
            if (draft.ChangedOnDisk) throw new InvalidOperationException($"{key} changed on disk. Reload it to use the external version.");
            using (_project.Lock()) write(draft.Value!);
            draft.Open(read());
            RefreshAssetResources();
            Report(saved?.Invoke() ?? $"Saved {key}");
        });
        ImGui.EndDisabled();
    }
}
