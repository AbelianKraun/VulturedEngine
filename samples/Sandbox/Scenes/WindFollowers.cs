using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// Paper boxes on the wind field, in a force zone that follows the wind: they slide with whatever air the fan makes around
/// them. H brings them and takes them away again.
/// </summary>
internal sealed class WindyBoxes : KeyScript
{
    private Node? _zone;

    internal Mesh Mesh { get; set; } = null!;
    internal Material Paper { get; set; } = null!;

    public override void Update(Time time)
    {
        if (Pressed(Key.H))
        {
            if (_zone is null)
            {
                _zone = new Node("Air") { Components = new() { ForceZone = new() { Size = new(26, 8, 26), Strength = 5, FollowWind = true } } };
                var ground = _zone.Add(new Node("Air ground") { Components = new() { Body = new() { Motion = BodyMotion.Static, BoxSize = new(26, 1, 26), StaticFriction = 0.2f, DynamicFriction = 0.2f } } });
                ground.Transform.Position = new(0, -0.5f, 0);
                for (var index = 0; index < 6; index++)
                {
                    var box = _zone.Add(new Node($"Paper box {index + 1}", Mesh, Paper));
                    box.Components = box.Components! with { Body = new() { Motion = BodyMotion.Dynamic, Mass = 0.2f } };
                    box.Transform.Position = new(-3 + index % 3 * 2.5f, 0.6f, 2 - index / 3 * 2.5f);
                    box.Transform.Scale = new(1.1f);
                }
                App.Spawn(_zone, Node);
            }
            else
            {
                App.Destroy(_zone);
                _zone = null;
            }
            Log.Info($"Wind demo: boxes follow the wind {(_zone is null ? "off" : "on")}");
        }
    }
}

/// <summary>H lets the realistic ocean take the scene's wind, which the weather drives, instead of its own.</summary>
internal sealed class WindySea : KeyScript
{
    public override void Update(Time time)
    {
        if (!Pressed(Key.H) || App.GetWater(Scene.Root.Find("Sea")!) is not { } sea) return;
        sea.Settings = sea.Settings with { FollowWind = !sea.Settings.FollowWind };
        Log.Info(FormattableString.Invariant($"Water demo: sea follows the wind {(sea.Settings.FollowWind ? "on" : "off")}, {Scene.Wind.Mean.Length():F1} m/s"));
    }
}

/// <summary>G starts a breeze that the volumetric fog drifts with, and stills it again.</summary>
internal sealed class WindyFog : KeyScript
{
    public override void Update(Time time)
    {
        if (!Pressed(Key.G)) return;
        var fog = Scene.Rendering.Fog;
        fog.FollowWind = !fog.FollowWind;
        fog.NoiseStrength = fog.FollowWind ? 1 : 0.3f;
        Scene.Wind.Velocity = fog.FollowWind ? new Vector2(-6, 3) : Vector2.Zero;
        Log.Info($"Atmosphere demo: fog follows the wind {(fog.FollowWind ? "on" : "off")}");
    }
}
