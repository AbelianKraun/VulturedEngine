using System.Numerics;

namespace Vultured;

public enum TouchPhase { Began, Moved, Ended }

/// <summary>A finger on the screen in this frame.</summary>
/// <param name="Id">Tells the fingers apart while they touch.</param>
/// <param name="Position">In the logical units of <c>App.Canvas</c> and <c>App.Gui</c>, Y down.</param>
/// <param name="Start">Where the finger came down.</param>
/// <param name="Delta">Movement since the last frame.</param>
/// <param name="Seconds">Real time since it came down.</param>
public readonly record struct InputTouch(int Id, Vector2 Position, Vector2 Start, Vector2 Delta, TouchPhase Phase, float Seconds);

/// <summary>An input context that reports fingers, which Silk.NET has no device for.</summary>
internal interface ITouchInput
{
    /// <summary>Whether the device has a touch screen, as far as is known.</summary>
    bool HasTouch { get; }
    /// <summary>A finger came down, moved or left, in the units of the context's mouse.</summary>
    event Action<int, TouchPhase, Vector2>? Touched;
}
