using Vultured.Physics;

namespace Vultured.Tests;

public class CharacterJumpWindowTests
{
    [Fact]
    public void A_coyote_jump_consumes_the_request_and_the_window()
    {
        var jump = new CharacterJumpWindow();
        jump.Advance(0.02f, coyoteTimeOnDeparture: 0.1f);
        jump.Advance(0.09f, coyoteTimeOnDeparture: null);
        jump.Request(0.1f);
        Assert.True(jump.TryConsume(grounded: false));
        jump.Request(0.1f);
        Assert.False(jump.TryConsume(grounded: false));
    }

    [Fact]
    public void Requests_expire_and_zero_buffer_allows_an_immediate_ground_jump()
    {
        var jump = new CharacterJumpWindow();
        jump.Request(0.1f);
        jump.Advance(0.1f, coyoteTimeOnDeparture: null);
        Assert.False(jump.TryConsume(grounded: true));
        jump.Request(0);
        Assert.True(jump.TryConsume(grounded: true));
    }
}
