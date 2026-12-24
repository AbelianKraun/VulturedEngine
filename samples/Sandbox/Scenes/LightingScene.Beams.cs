using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The light beam station: a foggy hall where a spot light outside throws shafts through a barred window and a lamp stands
/// behind a pillar, each with a shadow map. 6 flies there, 7 steps the scene's beam quality from Off, where both shine
/// through the walls, to High, 0 shapes the beam with a cookie or a light profile, Comma changes how much of it the fog
/// scatters and Z hangs six more shadowed lights for a total of eight.
/// </summary>
internal sealed partial class LightingScene
{
    private const string BeamView = "Light beams";
    private Node _beamHall = null!;
    private LightBeamDemo _beams = null!;

    private void BuildBeams(Vector3 o)
    {
        _beamHall = Scene.Root.Add(new Node("Beam hall"));
        _beamHall.Transform.Position = o;
        var plaster = Paint(new(0.42f, 0.40f, 0.38f, 1), roughness: 0.93f);
        var iron = Paint(new(0.10f, 0.10f, 0.11f, 1), metallic: 0.5f, roughness: 0.6f);
        var stone = Paint(new(0.36f, 0.34f, 0.32f, 1), roughness: 0.85f);
        Part("Hall floor", plaster, new(3, -0.05f, 0), new(23, 0.1f, 9));
        Part("Hall back wall", plaster, new(3, 2.5f, -4.4f), new(23, 5, 0.2f));

        // The wall with the window stands across the hall: an opening 2 m high and 2.4 m wide, barred both ways.
        const float wall = -3.6f;
        Part("Wall below", plaster, new(wall, 0.75f, -0.2f), new(0.25f, 1.5f, 8.2f));
        Part("Wall above", plaster, new(wall, 4.25f, -0.2f), new(0.25f, 1.5f, 8.2f));
        Part("Wall behind", plaster, new(wall, 2.5f, -2.85f), new(0.25f, 2, 2.9f));
        Part("Wall in front", plaster, new(wall, 2.5f, 2.45f), new(0.25f, 2, 2.9f));
        for (var i = 0; i < 4; i++)
            Part("Crossbar", iron, new(wall, 1.7f + i * 0.53f, -0.2f), new(0.1f, 0.14f, 2.4f));
        for (var i = 0; i < 4; i++)
            Part("Bar", iron, new(wall, 2.5f, -1.1f + i * 0.6f), new(0.08f, 2, 0.08f));

        Part("Pillar", stone, new(3.9f, 2.5f, 0.3f), new(0.6f, 5, 0.6f));
        Part("Pillar base", stone, new(3.9f, 0.15f, 0.3f), new(0.9f, 0.3f, 0.9f));

        _beams = _runtime.App.AddBehaviour<LightBeamDemo>(_beamHall);
        _beams.Cookie = StripeCookie();

        void Part(string name, Material material, Vector3 position, Vector3 scale)
        {
            var node = _beamHall.Add(new Node(name, Shared.Cube, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
        }
    }

    /// <summary>Three broad coloured stripes, like a filter in front of the lamp.</summary>
    private Texture StripeCookie()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        ReadOnlySpan<byte> colors = [255, 70, 40, 255, 60, 255, 110, 255, 60, 120, 255, 255];
        for (var i = 0; i < size * size; i++)
            colors.Slice(i / size * 3 / size * 4, 4).CopyTo(pixels.AsSpan(i * 4));
        return Own(new Texture(Device, size, size, pixels));
    }

    /// <summary>Makes the lights and the fog of the hall and changes their beams at runtime, through App and Scene only.</summary>
    internal sealed class LightBeamDemo : Behaviour
    {
        private static readonly string[] Shapes = ["plain", "cookie", "profile"];
        private readonly List<Node> _more = [];
        private Node _window = null!;
        private Node _lamp = null!;
        private int _shape;

        public Texture? Cookie { get; set; }
        public string Shape => Shapes[_shape];
        public float Scattering => App.GetLight(_window)!.FogScattering;
        public int Lights => 2 + _more.Count;

        public override void Start()
        {
            _window = Spot("Window light", new(-7.4f, 4.7f, -0.2f), new(1.2f, 0.1f, -0.2f), new Vector3(1f, 0.86f, 0.62f) * 260, 14, 0.42f);
            _lamp = Node.Add(new Node("Pillar lamp")
            {
                Components = new()
                {
                    PointLight = new()
                    {
                        Color = new(0.35f, 0.62f, 1), Intensity = 26, Range = 7, CastShadows = true, ShadowResolution = PointShadowResolution.High,
                    },
                },
            });
            _lamp.Transform.Position = new(5.4f, 1.9f, -0.9f);
            var fog = Scene.Rendering.Fog;
            fog.SetVolumes([.. fog.Volumes, FogVolume.Box(Node.WorldMatrix.Translation + new Vector3(2, 2.4f, 0), new(11.5f, 3.4f, 5.6f), 0.07f)]);
        }

        public void NextQuality()
        {
            var fog = Scene.Rendering.Fog;
            fog.BeamQuality = (FogBeamQuality)(((int)fog.BeamQuality + 1) % 4);
            Log.Info($"Light beam demo: beam quality {fog.BeamQuality}.");
        }

        public void NextStrength()
        {
            var light = App.GetLight(_window)!;
            light.FogScattering = light.FogScattering switch { 1 => 3, 3 => 0, _ => 1 };
            Log.Info(FormattableString.Invariant($"Light beam demo: the fog scatters {light.FogScattering:0.#} of the window light."));
        }

        public void NextShape()
        {
            _shape = (_shape + 1) % Shapes.Length;
            var light = App.GetLight(_window)!;
            light.Cookie = Shape == "cookie" ? Cookie : null;
            light.Profile = Shape == "profile" ? App.LoadLightProfile("builtin:NarrowSpot") : null;
            Log.Info($"Light beam demo: {Shape} beam.");
        }

        public void ToggleMore()
        {
            if (_more.Count > 0)
            {
                foreach (var node in _more) Node.Remove(node);
                _more.Clear();
            }
            else
                for (var i = 0; i < 6; i++)
                {
                    var hue = i / 6f;
                    _more.Add(Spot($"Ceiling light {i + 1}", new(-2.2f + i * 1.9f, 4.9f, 1.2f), new(-1.4f + i * 1.5f, 0, -0.8f),
                        SharedAssets.HueToRgb(hue) * 50, 8, 0.34f));
                }
            Log.Info($"Light beam demo: {Lights} shadowed lights.");
        }

        private Node Spot(string name, Vector3 position, Vector3 target, Vector3 color, float range, float angle)
        {
            var node = Node.Add(new Node(name)
            {
                Components = new()
                {
                    SpotLight = new()
                    {
                        Color = color, Range = range, InnerAngle = angle * 0.8f, OuterAngle = angle, CastShadows = true,
                        ShadowResolution = PointShadowResolution.High,
                    },
                },
            });
            node.Transform.Position = position;
            node.PointAlong(target - position);
            return node;
        }
    }

    private void BeamsKeyDown(Key key)
    {
        if (key == Key.Number6) SetView(Array.FindIndex(Views, view => view.Name == BeamView));
        if (Views[_view].Name != BeamView) return;
        if (key == Key.Number7) _beams.NextQuality();
        if (key == Key.Number0) _beams.NextShape();
        if (key == Key.Comma) _beams.NextStrength();
        if (key == Key.Z) _beams.ToggleMore();
    }
}
