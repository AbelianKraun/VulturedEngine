namespace Vultured;

/// <summary>What the picture is drawn with after a change, as <see cref="QualityControl.Changed"/> reports it.</summary>
/// <param name="Tier">The name of the tier drawn.</param>
/// <param name="ResolutionScale">The resolution scale drawn.</param>
/// <param name="Automatic">Whether <see cref="QualityControl.Automatic"/> made the change.</param>
/// <param name="Reason">Why, for a log or a debug line.</param>
public readonly record struct QualityChange(string Tier, float ResolutionScale, bool Automatic, string Reason);

/// <summary>
/// The quality tiers of the game, as <c>App.Quality</c>: which one the player chose, the one drawn now, and the automatic
/// mode that lowers and raises the picture to hold a frame rate. The player's choices are part of <see cref="PlayerOptions"/>
/// and kept with them; what the automatic mode does is not kept.
/// </summary>
public sealed class QualityControl
{
    private readonly PlayerOptions _options;
    private readonly ScriptEvent<QualityChange> _changed = new();
    private readonly FrameBudget _budget = new();
    private IReadOnlyList<QualityTier> _tiers = QualityTier.Standard;
    private (int Tier, bool Automatic, int Target) _applied = (-1, false, 0);

    internal QualityControl(PlayerOptions options)
    {
        _options = options;
        Active = QualityTier.Authored;
    }

    /// <summary>
    /// The tiers the player can choose, the cheapest first: those of the project settings, until a script sets others for
    /// the rest of the session. A chosen tier that is gone gives way to the default.
    /// </summary>
    /// <exception cref="ArgumentException">There is no tier, two share a name, or a value is out of its range.</exception>
    public IReadOnlyList<QualityTier> Tiers
    {
        get => _tiers;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            QualityTier[] tiers = [.. value];
            QualityTier.Validate(tiers);
            _tiers = tiers;
            _applied.Tier = -1;
            Follow();
            _options.TiersChanged();
        }
    }

    /// <summary>The tier the player chose, <see cref="PlayerOptions.Quality"/>. The automatic mode never goes above it.</summary>
    public QualityTier Chosen => _tiers[ChosenIndex];

    /// <summary>What is drawn now: the chosen tier, or what the automatic mode made of it.</summary>
    public QualityTier Active { get; private set; }

    /// <summary>The resolution scale drawn now.</summary>
    public float ResolutionScale => Active.ResolutionScale;

    /// <summary>Holds <see cref="TargetFrameRate"/> by lowering the resolution, then the tier. The same as <see cref="PlayerOptions.AutoQuality"/>.</summary>
    public bool Automatic { get => _options.AutoQuality; set => _options.AutoQuality = value; }

    /// <summary>The frame rate the automatic mode holds. The same as <see cref="PlayerOptions.TargetFrameRate"/>.</summary>
    public int TargetFrameRate { get => _options.TargetFrameRate; set => _options.TargetFrameRate = value; }

    /// <summary>The picture changed, by the player, a script or the automatic mode. A handler that a behaviour adds goes away with it.</summary>
    public event Action<QualityChange> Changed { add => _changed.Add(value); remove => _changed.Remove(value); }

    /// <summary>The tier with this name in any case, or null.</summary>
    public QualityTier? Find(string name) => _tiers.FirstOrDefault(tier => tier.Is(name));

    /// <summary>Chooses a tier, as the player does in the settings menu.</summary>
    /// <exception cref="ArgumentException">There is no such tier.</exception>
    public void Set(string name) => _options.Quality = name;

    private int ChosenIndex
    {
        get
        {
            var index = Index(_options.Quality);
            return index >= 0 ? index : Index(_options.Defaults.Quality) is var standard and >= 0 ? standard : _tiers.Count - 1;
        }
    }

    private int Index(string name)
    {
        for (var i = 0; i < _tiers.Count; i++)
            if (_tiers[i].Is(name)) return i;
        return -1;
    }

    /// <summary>The project's tiers at the start of a session.</summary>
    internal void Start(IReadOnlyList<QualityTier> tiers)
    {
        _tiers = tiers;
        _applied.Tier = -1;
    }

    /// <summary>Takes up the player's options. The automatic mode starts over when one of its own changed.</summary>
    internal void Follow()
    {
        var wanted = (ChosenIndex, Automatic, TargetFrameRate);
        if (wanted == _applied) return;
        _applied = wanted;
        _budget.Reset(ChosenIndex);
        Draw(Chosen, automatic: false, "chosen");
    }

    /// <summary>Takes the cost of a frame for the automatic mode.</summary>
    /// <param name="hold">The frame does not count, because a scene is loading.</param>
    internal void Advance(in FrameCost cost, bool hold)
    {
        if (!Automatic) return;
        if (hold)
        {
            _budget.Hold();
            return;
        }
        if (_budget.Add(in cost, 1f / TargetFrameRate, ChosenIndex) is not { } reason) return;
        var tier = _tiers[_budget.Current.Tier];
        Draw(tier with { ResolutionScale = MathF.Max(tier.ResolutionScale * _budget.Current.Scale, QualityTier.MinResolutionScale) }, automatic: true, reason);
    }

    private void Draw(QualityTier tier, bool automatic, string reason)
    {
        if (tier == Active) return;
        Active = tier;
        if (automatic) Log.Info(FormattableString.Invariant($"Automatic quality: {tier.Name} at {tier.ResolutionScale * 100:0} % resolution ({reason})."));
        _changed.Raise(new(tier.Name, tier.ResolutionScale, automatic, reason));
    }
}
