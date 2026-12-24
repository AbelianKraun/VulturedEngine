using Vultured.Physics;

namespace Vultured;

/// <summary>
/// The Ragdoll component: bodies on the bones of the Animator on the same node. They follow the animation until the
/// character falls, feel what hits them, and carry the bones while it lies. <c>App.GetCharacterRagdoll</c> drives it.
/// </summary>
public sealed record RagdollSettings
{
    /// <summary>Asset key of the <c>.ragdoll</c> file, or a name given to <c>App.Ragdolls.Register</c>. Empty makes one from the model as the scene starts.</summary>
    public string Profile { get; init; } = "";
    /// <summary>Lies down as soon as the scene starts.</summary>
    public bool StartLimp { get; init; }
    /// <summary>
    /// The bodies follow the animation, so that moving things bump into the limbs and a hard one knocks the character over.
    /// Without it they exist only while the character reacts or lies, which suits a crowd.
    /// </summary>
    public bool FollowAnimation { get; init; } = true;
    /// <summary>Layer 0 to 31 of the bodies.</summary>
    public int Layer { get; init; }
    /// <summary>A moving body that hits with at least this impulse, in N·s, knocks the character over. 0 never does.</summary>
    public float KnockdownImpulse { get; init; } = 80;
    /// <summary>A moving body that hits with at least this impulse, in N·s, makes the character flinch. 0 never does.</summary>
    public float ReactionImpulse { get; init; } = 8;
    /// <summary>Seconds a flinch lasts, with the way back to the animation.</summary>
    public float ReactionTime { get; init; } = 0.7f;
    /// <summary>How hard flinching limbs pull back to the animation. 1 suits a person.</summary>
    public float ReactionStrength { get; init; } = 1;
    /// <summary>How much the joints of a lying character resist turning. 0 is a rag; 10 falls stiffly.</summary>
    public float JointFriction { get; init; } = 2;
    /// <summary>Seconds after it came to rest that the character gets up by itself. 0 waits for a script.</summary>
    public float GetUpAfter { get; init; }
    /// <summary>Seconds the lying pose takes to blend into the animation.</summary>
    public float GetUpTime { get; init; } = 0.6f;
    /// <summary>Clip that gets up from the back. Empty blends straight into what the Animator plays.</summary>
    public string FaceUpClip { get; init; } = "";
    /// <summary>Clip that gets up from the front.</summary>
    public string FaceDownClip { get; init; } = "";

    /// <exception cref="ArgumentException">A setting is out of range.</exception>
    public void Validate()
    {
        if (Profile is null || FaceUpClip is null || FaceDownClip is null) throw new ArgumentException("The profile and the clips cannot be null.");
        if (Layer is < 0 or >= PhysicsLayers.Count) throw new ArgumentException("The ragdoll layer goes from 0 to 31.");
        Check(KnockdownImpulse, 0, float.MaxValue, "knockdown impulse cannot be negative");
        Check(ReactionImpulse, 0, float.MaxValue, "reaction impulse cannot be negative");
        Check(ReactionTime, 0.1f, 10, "reaction time goes from 0.1 to 10 seconds");
        Check(ReactionStrength, 0, 10, "reaction strength goes from 0 to 10");
        Check(JointFriction, 0, 100, "joint friction goes from 0 to 100");
        Check(GetUpAfter, 0, float.MaxValue, "wait before getting up cannot be negative");
        Check(GetUpTime, 0.01f, 10, "get-up time goes from 0.01 to 10 seconds");

        static void Check(float value, float min, float max, string rule)
        {
            if (!(value >= min && value <= max) || !float.IsFinite(value)) throw new ArgumentException($"The {rule}.");
        }
    }
}
