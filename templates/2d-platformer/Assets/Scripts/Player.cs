using System.Numerics;
using Vultured;
using Vultured.Audio;
using Vultured.Physics2D;

namespace Scripts;

/// <summary>
/// Runs and jumps with the Move and Jump actions of Game.input.json. The Character controller 2D component of the node
/// does the moving: its speed, jump, gravity, slopes and push force are in the inspector.
/// </summary>
public sealed class Player : Behaviour
{
    [Range(0, 1), Tooltip("Share of the upward speed left when Jump is let go early: a short press is a low jump.")]
    public float ShortJump = 0.45f;

    private CharacterController2D _character = null!;
    private SpriteAnimator _animator = null!;
    private SoundBuffer _jumpSound = null!, _hurtSound = null!;
    private Vector2 _start;
    private bool _rising;

    /// <summary>Set to false to stop listening to the player, as at the end of the level.</summary>
    public bool HasControl { get; set; } = true;

    public override void Start()
    {
        _character = App.GetCharacter2D(Node) ?? throw new InvalidOperationException("Add a Character controller 2D to the player.");
        _animator = App.GetSpriteAnimator(Node) ?? throw new InvalidOperationException("Add a Sprite animator to the player.");
        _start = _character.Position;
        // Made here, so the project needs no sound files.
        _jumpSound = App.CreateSound(ToneSynth.Beep(520, 0.07f, 0.1f));
        _hurtSound = App.CreateSound(ToneSynth.Beep(140, 0.25f, 0.2f));
    }

    public override void Update(Time time)
    {
        var move = HasControl ? App.Input.Vector("Move") : Vector2.Zero;
        var jump = App.Input.Action("Jump");

        _character.Move(move.X * _character.Settings.MoveSpeed);
        // Down lets go of a plank.
        if (move.Y < -0.6f) _character.DropThrough();
        // A press just before landing or just after an edge still jumps: see Jump buffer and Coyote time in the component.
        if (HasControl && jump.Pressed) _character.Jump();

        var velocity = _character.Velocity;
        // A buffered jump may start after its key came up, and is a low one too.
        if (velocity.Y > 0 && (jump.Released || !_rising && !jump.Held)) _character.Velocity = velocity with { Y = velocity.Y * ShortJump };
        if (velocity.Y > 0 && !_rising) App.PlaySound(_jumpSound);
        _rising = velocity.Y > 0;

        if (MathF.Abs(move.X) > 0.1f) _animator.FlipX = move.X < 0;
        _animator.Play(!_character.IsGrounded ? (_rising ? "Jump" : "Fall") : MathF.Abs(velocity.X) > 0.4f ? "Run" : "Idle");
    }

    /// <summary>Makes <paramref name="place"/> the point where <see cref="Respawn"/> puts the player.</summary>
    public void SetStart(Vector2 place) => _start = place;

    /// <summary>Puts the player back at the start or at the last checkpoint.</summary>
    public void Respawn()
    {
        Log.Info($"The player went back to {_start.X:0}, {_start.Y:0}.");
        App.PlaySound(_hurtSound);
        (_character.Position, _character.Velocity) = (_start, Vector2.Zero);
        App.GetCamera2D(Scene.MainCameraNode!)?.Shake(0.2f, 0.3f);
    }
}
