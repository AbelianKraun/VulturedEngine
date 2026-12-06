namespace Vultured.Physics;

internal sealed class CharacterJumpWindow
{
    private float _coyoteTime;
    private float? _bufferTime;

    public void Request(float bufferTime) => _bufferTime = bufferTime;

    public bool TryConsume(bool grounded)
    {
        if (!_bufferTime.HasValue || (!grounded && _coyoteTime <= 0)) return false;
        Reset();
        return true;
    }

    public void Advance(float seconds, float? coyoteTimeOnDeparture)
    {
        _coyoteTime = coyoteTimeOnDeparture ?? MathF.Max(0, _coyoteTime - seconds);
        _bufferTime = _bufferTime > seconds ? _bufferTime - seconds : null;
    }

    public void Reset()
    {
        _coyoteTime = 0;
        _bufferTime = null;
    }
}
