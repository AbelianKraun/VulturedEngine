using Silk.NET.Input;
using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class DrivingTests : GameTest
{
    [Test]
    public async Task The_car_drives_off_and_goes_back_to_the_start()
    {
        var car = Assert.NotNull(App.GetVehicle(Find("Car")));
        var start = car.Body.Position;

        Input.Press(Key.W);
        await Until(() => car.ForwardSpeed > 5);
        Input.Release(Key.W);

        await Input.Tap(Key.R);
        Assert.Near(start, car.Body.Position, tolerance: 0.5f);
    }
}
