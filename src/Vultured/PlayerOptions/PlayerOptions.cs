using Vultured.Ui;

namespace Vultured;

/// <summary>
/// The player's own choices about how the game looks and answers, as <c>App.Options</c>, shared by its scenes. A change
/// takes effect in the next frame and is kept in <see cref="AppServices.Settings"/>. What the player has not chosen comes
/// from the project settings. The window, the buses and the bindings have theirs in <see cref="AppServices.Window"/>,
/// <see cref="AudioBus.UserVolume"/> and <see cref="InputActions.Rebind"/>; <see cref="SettingsMenu"/> shows them together.
/// </summary>
public sealed class PlayerOptions
{
    internal const string SettingsSection = "vultured.options", CameraSection = "vultured.camera";

    private readonly ScriptEvent<PlayerOptions> _changed = new();
    private Func<SaveSection>? _settings;
    private PlayerOptionSettings _current = new();
    private Gui? _gui;

    public PlayerOptions() => Graphics = new(this);

    /// <summary>The quality tiers, as <see cref="AppServices.Quality"/>.</summary>
    internal QualityControl Graphics { get; }

    /// <summary>What the project gives a new player.</summary>
    public PlayerOptionSettings Defaults { get; private set; } = new();

    /// <summary>Every value at once. Setting it checks and keeps the ones that differ.</summary>
    /// <exception cref="ArgumentException">A value is out of its range, or there is no such quality tier.</exception>
    public PlayerOptionSettings Current
    {
        get => _current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            if (value.Quality != _current.Quality)
            {
                var tier = Graphics.Find(value.Quality)
                    ?? throw new ArgumentException($"There is no quality tier '{value.Quality}'. The game has {string.Join(", ", Graphics.Tiers.Select(tier => tier.Name))}.");
                value = value with { Quality = tier.Name };
            }
            if (value == _current) return;
            var before = _current;
            _current = value;
            Write(before);
            Apply();
        }
    }

    /// <summary>
    /// Size of the text and controls of <see cref="Gui"/>, from 0.75 to 2. Text that a script draws with Canvas2D or the
    /// world text of a scene can read it and follow.
    /// </summary>
    public float TextScale { get => _current.TextScale; set => Current = _current with { TextScale = Clamp(value, PlayerOptionSettings.MinTextScale, PlayerOptionSettings.MaxTextScale) }; }
    /// <summary>Draws the GUI in black, white and yellow with thick borders, whatever its theme.</summary>
    public bool HighContrast { get => _current.HighContrast; set => Current = _current with { HighContrast = value }; }
    /// <summary>Shifts the colours of the 3D picture for a colour-blind player. The GUI and Canvas2D keep theirs.</summary>
    public ColorFilter ColorFilter { get => _current.ColorFilter; set => Current = _current with { ColorFilter = value }; }
    /// <summary>How far <see cref="ColorFilter"/> goes, from 0 to 1.</summary>
    public float ColorFilterStrength { get => _current.ColorFilterStrength; set => Current = _current with { ColorFilterStrength = Clamp(value, 0, 1) }; }
    /// <summary>Size of camera shakes, from 0 (off, for players they make ill) to 1. The same as <see cref="AppServices.ShakeScale"/>.</summary>
    public float CameraShake { get => _current.CameraShake; set => Current = _current with { CameraShake = Clamp(value, 0, 1) }; }
    /// <summary>Length of the motion blur of the scenes that have it, from 0 (off) to 1.</summary>
    public float MotionBlur { get => _current.MotionBlur; set => Current = _current with { MotionBlur = Clamp(value, 0, 1) }; }
    /// <summary>
    /// The name of the <see cref="QualityTier"/> that says how much of the scene's <see cref="Scene.Rendering"/> is drawn.
    /// The scene's settings stay as they are. <see cref="AppServices.Quality"/> has the tiers.
    /// </summary>
    public string Quality { get => _current.Quality; set => Current = _current with { Quality = value }; }
    /// <summary>Lowers the resolution and then the tier by itself to hold <see cref="TargetFrameRate"/>, and raises them again.</summary>
    public bool AutoQuality { get => _current.AutoQuality; set => Current = _current with { AutoQuality = value }; }
    /// <summary>The frame rate <see cref="AutoQuality"/> holds, from 15 to 360.</summary>
    public int TargetFrameRate { get => _current.TargetFrameRate; set => Current = _current with { TargetFrameRate = value }; }
    /// <summary>Factor for the mouse in actions with the role <see cref="InputActionRole.Look"/>, from 0.1 to 5.</summary>
    public float MouseSensitivity { get => _current.MouseSensitivity; set => Current = _current with { MouseSensitivity = Clamp(value, PlayerOptionSettings.MinSensitivity, PlayerOptionSettings.MaxSensitivity) }; }
    /// <summary>As <see cref="MouseSensitivity"/>, for the sticks of a gamepad.</summary>
    public float GamepadSensitivity { get => _current.GamepadSensitivity; set => Current = _current with { GamepadSensitivity = Clamp(value, PlayerOptionSettings.MinSensitivity, PlayerOptionSettings.MaxSensitivity) }; }
    /// <summary>Turns the vertical direction of actions with the role <see cref="InputActionRole.Look"/> round.</summary>
    public bool InvertLookY { get => _current.InvertLookY; set => Current = _current with { InvertLookY = value }; }
    /// <summary>A press of an action with the role <see cref="InputActionRole.Hold"/> keeps it down until the next press.</summary>
    public bool ToggleHolds { get => _current.ToggleHolds; set => Current = _current with { ToggleHolds = value }; }
    /// <summary>Shows what is said aloud as text; <see cref="AppServices.Subtitles"/> has it. A text without a voice always shows.</summary>
    public bool Subtitles { get => _current.Subtitles; set => Current = _current with { Subtitles = value }; }
    /// <summary>Size of the subtitles on top of <see cref="TextScale"/>, from 0.75 to 2.</summary>
    public float SubtitleSize { get => _current.SubtitleSize; set => Current = _current with { SubtitleSize = Clamp(value, PlayerOptionSettings.MinSubtitleSize, PlayerOptionSettings.MaxSubtitleSize) }; }
    /// <summary>How dark the box behind the subtitles is, from 0 (none) to 1 (black).</summary>
    public float SubtitleBackground { get => _current.SubtitleBackground; set => Current = _current with { SubtitleBackground = Clamp(value, 0, 1) }; }
    /// <summary>Puts the speaker's name before a subtitle. Without it the text itself has the speaker's colour.</summary>
    public bool SubtitleNames { get => _current.SubtitleNames; set => Current = _current with { SubtitleNames = value }; }

    /// <summary>A value changed. A handler that a behaviour adds goes away with it.</summary>
    public event Action<PlayerOptions> Changed { add => _changed.Add(value); remove => _changed.Remove(value); }

    /// <summary>Forgets the player's choices and goes back to the project's.</summary>
    public void Reset() => Current = Defaults;

    /// <summary>
    /// Takes the project's defaults with the player's choices on top, before the first scene of a session. Null for both
    /// ends the session with neutral values that nothing keeps.
    /// </summary>
    /// <param name="tiers">The project's quality tiers; null has the standard ones.</param>
    internal void Start(PlayerOptionSettings? defaults, Func<SaveSection>? settings, IReadOnlyList<QualityTier>? tiers = null)
    {
        Graphics.Start(tiers ?? QualityTier.Standard);
        Defaults = defaults ?? new();
        Defaults = Defaults with { Quality = Tier(Defaults.Quality, Graphics.Tiers[^1].Name) };
        _settings = settings;
        _current = Read(Defaults);
        Apply();
    }

    /// <summary>The tier's name as the project writes it, or <paramref name="fallback"/> for one the game no longer has.</summary>
    private string Tier(string name, string fallback)
    {
        if (Graphics.Find(name) is { } tier) return tier.Name;
        Log.Warning($"There is no quality tier '{name}'; {fallback} takes its place.");
        return fallback;
    }

    /// <summary>A script gave the game other tiers.</summary>
    internal void TiersChanged() => _changed.Raise(this);

    /// <summary>The GUI that follows <see cref="TextScale"/> and <see cref="HighContrast"/>.</summary>
    internal void Attach(Gui gui)
    {
        _gui = gui;
        Apply();
    }

    private void Apply()
    {
        if (_gui is not null) (_gui.TextScale, _gui.HighContrast) = (TextScale, HighContrast);
        _filter = ColorFilterShift.Create(ColorFilter, ColorFilterStrength);
        Graphics.Follow();
        _changed.Raise(this);
    }

    private PlayerOptionSettings Read(PlayerOptionSettings defaults)
    {
        if (_settings?.Invoke() is not { } all) return defaults;
        var read = defaults;
        // Reading must not create the sections, or every game would write settings it does not have.
        if (Open(CameraSection) is { } camera) read = read with { CameraShake = Clamp(camera.Get("shake", read.CameraShake), 0, 1) };
        if (Open(SettingsSection) is not { } saved) return read;
        read = read with
        {
            TextScale = Clamp(saved.Get("textScale", read.TextScale), PlayerOptionSettings.MinTextScale, PlayerOptionSettings.MaxTextScale),
            HighContrast = saved.Get("highContrast", read.HighContrast),
            ColorFilter = Known(saved.Get("colorFilter", read.ColorFilter), read.ColorFilter),
            ColorFilterStrength = Clamp(saved.Get("colorFilterStrength", read.ColorFilterStrength), 0, 1),
            MotionBlur = Clamp(saved.Get("motionBlur", read.MotionBlur), 0, 1),
            Quality = Tier(saved.Get("quality", read.Quality), read.Quality),
            AutoQuality = saved.Get("autoQuality", read.AutoQuality),
            TargetFrameRate = Math.Clamp(saved.Get("targetFrameRate", read.TargetFrameRate), PlayerOptionSettings.MinTargetFrameRate, PlayerOptionSettings.MaxTargetFrameRate),
            MouseSensitivity = Clamp(saved.Get("mouseSensitivity", read.MouseSensitivity), PlayerOptionSettings.MinSensitivity, PlayerOptionSettings.MaxSensitivity),
            GamepadSensitivity = Clamp(saved.Get("gamepadSensitivity", read.GamepadSensitivity), PlayerOptionSettings.MinSensitivity, PlayerOptionSettings.MaxSensitivity),
            InvertLookY = saved.Get("invertLookY", read.InvertLookY),
            ToggleHolds = saved.Get("toggleHolds", read.ToggleHolds),
            Subtitles = saved.Get("subtitles", read.Subtitles),
            SubtitleSize = Clamp(saved.Get("subtitleSize", read.SubtitleSize), PlayerOptionSettings.MinSubtitleSize, PlayerOptionSettings.MaxSubtitleSize),
            SubtitleBackground = Clamp(saved.Get("subtitleBackground", read.SubtitleBackground), 0, 1),
            SubtitleNames = saved.Get("subtitleNames", read.SubtitleNames),
        };
        return read;

        SaveSection? Open(string name)
        {
            if (!all.Has(name)) return null;
            try { return all.Section(name); }
            catch (InvalidOperationException error)
            {
                Log.Warning($"The saved options are dropped: {error.Message}");
                all.Remove(name);
                return null;
            }
        }

        static T Known<T>(T value, T fallback) where T : struct, Enum => Enum.IsDefined(value) ? value : fallback;
    }

    /// <summary>Keeps what differs from <paramref name="before"/>, and forgets what is the project's default again.</summary>
    private void Write(PlayerOptionSettings before)
    {
        if (_settings?.Invoke() is not { } all) return;
        Keep(CameraSection, "shake", before.CameraShake, _current.CameraShake, Defaults.CameraShake);
        Keep(SettingsSection, "textScale", before.TextScale, _current.TextScale, Defaults.TextScale);
        Keep(SettingsSection, "highContrast", before.HighContrast, _current.HighContrast, Defaults.HighContrast);
        Keep(SettingsSection, "colorFilter", before.ColorFilter, _current.ColorFilter, Defaults.ColorFilter);
        Keep(SettingsSection, "colorFilterStrength", before.ColorFilterStrength, _current.ColorFilterStrength, Defaults.ColorFilterStrength);
        Keep(SettingsSection, "motionBlur", before.MotionBlur, _current.MotionBlur, Defaults.MotionBlur);
        Keep(SettingsSection, "quality", before.Quality, _current.Quality, Defaults.Quality);
        Keep(SettingsSection, "autoQuality", before.AutoQuality, _current.AutoQuality, Defaults.AutoQuality);
        Keep(SettingsSection, "targetFrameRate", before.TargetFrameRate, _current.TargetFrameRate, Defaults.TargetFrameRate);
        Keep(SettingsSection, "mouseSensitivity", before.MouseSensitivity, _current.MouseSensitivity, Defaults.MouseSensitivity);
        Keep(SettingsSection, "gamepadSensitivity", before.GamepadSensitivity, _current.GamepadSensitivity, Defaults.GamepadSensitivity);
        Keep(SettingsSection, "invertLookY", before.InvertLookY, _current.InvertLookY, Defaults.InvertLookY);
        Keep(SettingsSection, "toggleHolds", before.ToggleHolds, _current.ToggleHolds, Defaults.ToggleHolds);
        Keep(SettingsSection, "subtitles", before.Subtitles, _current.Subtitles, Defaults.Subtitles);
        Keep(SettingsSection, "subtitleSize", before.SubtitleSize, _current.SubtitleSize, Defaults.SubtitleSize);
        Keep(SettingsSection, "subtitleBackground", before.SubtitleBackground, _current.SubtitleBackground, Defaults.SubtitleBackground);
        Keep(SettingsSection, "subtitleNames", before.SubtitleNames, _current.SubtitleNames, Defaults.SubtitleNames);

        void Keep<T>(string section, string key, T old, T value, T standard)
        {
            if (EqualityComparer<T>.Default.Equals(old, value)) return;
            if (!EqualityComparer<T>.Default.Equals(value, standard)) all.Section(section).Set(key, value);
            else if (all.Has(section))
            {
                var saved = all.Section(section);
                saved.Remove(key);
                if (saved.Keys.Count == 0) all.Remove(section);
            }
        }
    }

    private static float Clamp(float value, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : throw new ArgumentOutOfRangeException(nameof(value), value, $"The option must be a number from {min} to {max}.");

    // The picture

    private ColorFilterShift _filter;

    /// <summary>The scene's settings as the quality lets them through: the same object, or a copy that shares its parts.</summary>
    internal SceneRendering Reduce(SceneRendering scene) => Graphics.Active.Limit(scene);

    /// <summary>The blended look of a view with the player's quality, motion blur and colour filter.</summary>
    internal void Adjust(BlendedPost look)
    {
        look.PostProcessing = Adjust(look.PostProcessing);
        if (!Graphics.Active.LightShafts) (look.GodRayStrength, look.LensFlareStrength) = (0, 0);
        if (!Graphics.Active.Bloom) look.BloomStrength = 0;
    }

    /// <summary>As <see cref="Adjust(BlendedPost)"/>, for the post settings of one view: the same object when the player changes nothing.</summary>
    internal PostProcessSettings Adjust(PostProcessSettings post)
    {
        post = Graphics.Active.Limit(post);
        if (_filter == default && (MotionBlur >= 1 || !post.MotionBlur)) return post;
        return post with { Filter = _filter, MotionBlur = post.MotionBlur && MotionBlur > 0, ShutterAngle = post.ShutterAngle * MotionBlur };
    }
}
