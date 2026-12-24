using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

/// <summary>
/// The light profile corridor: lamps with different photometric profiles beside a wall, whose light is the shape of the
/// lamp, and two characters under two lights that share the floor but each light and shade only one of them. 8 swaps the
/// characters' light channels and 9 hands every lamp the profile of its neighbour.
/// </summary>
internal sealed partial class LightingScene
{
    private LightProfileDemo _profileDemo = null!;

    private void BuildProfiles(Vector3 o)
    {
        var plaster = Paint(new(0.62f, 0.60f, 0.57f, 1), roughness: 0.93f);
        var brass = Paint(new(0.45f, 0.33f, 0.16f, 1), metallic: 0.8f, roughness: 0.35f);
        Add("Corridor floor", Shared.Cube, plaster, o + new Vector3(0.5f, -0.02f, 0.4f), new(14, 0.1f, 4.6f));
        Add("Corridor wall", Shared.Cube, plaster, o + new Vector3(0.5f, 1.9f, -1.9f), new(14, 3.8f, 0.2f));

        // Lamps hang straight down with their horizontal angle 0 towards the wall.
        var down = Quaternion.CreateFromRotationMatrix(new Matrix4x4(0, 0, -1, 0, -1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1));
        var lamps = new List<Node>();
        for (var i = 0; i < 4; i++)
        {
            var position = o + new Vector3(-5.4f + i * 2.1f, 3.1f, -1.35f);
            var node = i == 0
                ? Scene.CreateSpotLight($"Lamp {i + 1}", position, -Vector3.UnitY, new()
                {
                    Color = new(1f, 0.86f, 0.68f), Intensity = 0.2f, Range = 9, InnerAngle = 1.2f, OuterAngle = 1.4f,
                    Profile = LightProfile.BuiltInKeys[0], UseProfileIntensity = true, Channels = LightChannels.Default,
                })
                : Scene.CreatePointLight($"Lamp {i + 1}", position, new()
                {
                    Color = i == 3 ? new(0.7f, 0.85f, 1f) : new(1f, 0.86f, 0.68f), Intensity = 0.2f, Range = 9,
                    Profile = i < 3 ? LightProfile.BuiltInKeys[i] : null, UseProfileIntensity = true, Channels = LightChannels.Default,
                });
            node.Transform.Rotation = down;
            Add("Lamp housing", Shared.Cube, brass, position + new Vector3(0, 0.16f, 0), new(0.16f, 0.14f, 0.16f));
            lamps.Add(node);
        }

        // Two channels of their own for the characters, next to the default one of the floor and the wall.
        const uint first = 1u << 8, second = 1u << 9;
        var characters = new List<Node>();
        foreach (var (x, channel, color) in new[] { (3.9f, first, new Vector4(0.85f, 0.82f, 0.78f, 1)), (5.7f, second, new Vector4(0.85f, 0.82f, 0.78f, 1)) })
        {
            var model = Own(Model.Create(Device, Renderer, RagdollHumanoid.Create(color)));
            model.Root.Name = $"Character {characters.Count + 1}";
            Scene.Root.Add(model.Root);
            model.Root.Transform.Position = o + new Vector3(x, 0.04f, 0.3f);
            characters.Add(model.Root);
            LightProfileDemo.SetChannels(model.Root, channel);
        }
        var middle = o + new Vector3(4.8f, 0.9f, 0.3f);
        CharacterLight("Warm light", o + new Vector3(2.2f, 3.4f, 3f), new(1f, 0.55f, 0.25f), first);
        CharacterLight("Cool light", o + new Vector3(7.4f, 3.4f, 3f), new(0.3f, 0.6f, 1f), second);

        _profileDemo = _runtime.App.AddBehaviour<LightProfileDemo>(lamps[0]);
        _profileDemo.Lamps = lamps;
        _profileDemo.Characters = characters;
        _profileDemo.ShineCross(lamps[^1]);

        void CharacterLight(string name, Vector3 position, Vector3 color, uint channel) =>
            Scene.CreateSpotLight(name, position, middle - position, new()
            {
                Color = color, Intensity = 60, Range = 11, InnerAngle = 0.4f, OuterAngle = 0.6f, CastShadows = true,
                Channels = LightChannels.Default | channel, ShadowChannels = channel,
            });
    }

    /// <summary>Changes light channels and profiles at runtime, through App and Scene only.</summary>
    internal sealed class LightProfileDemo : Behaviour
    {
        public IReadOnlyList<Node> Lamps { get; set; } = [];
        public IReadOnlyList<Node> Characters { get; set; } = [];

        /// <summary>Makes up a light shape for one lamp: four beams across, as from a cross-shaped slit.</summary>
        public void ShineCross(Node lamp)
        {
            float[] vertical = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90], horizontal = [0, 15, 30, 45, 60, 75, 90];
            var candela = new float[vertical.Length * horizontal.Length];
            for (var h = 0; h < horizontal.Length; h++)
                for (var v = 0; v < vertical.Length; v++)
                {
                    var beam = MathF.Pow(MathF.Cos(float.DegreesToRadians(horizontal[h] * 2)), 4);
                    candela[h * vertical.Length + v] = 150 * MathF.Max(0, MathF.Cos(float.DegreesToRadians(vertical[v]))) * (0.08f + 0.92f * beam);
                }
            App.GetLight(lamp)!.Profile = LightProfile.Create(vertical, horizontal, candela);
        }

        public void SwapChannels()
        {
            var channels = Characters.Select(character => LightChannels.Of(Renderers(character).First())).ToArray();
            for (var i = 0; i < Characters.Count; i++) SetChannels(Characters[i], channels[(i + 1) % channels.Length]);
            Log.Info($"Light profile demo: the first character takes light on channels {channels[1]:X}.");
        }

        public void ShiftProfiles()
        {
            var profiles = Lamps.Select(lamp => App.GetLight(lamp)!.Profile).ToArray();
            for (var i = 0; i < Lamps.Count; i++) App.GetLight(Lamps[i])!.Profile = profiles[(i + 1) % profiles.Length];
            Log.Info($"Light profile demo: the first lamp has the profile {App.GetLight(Lamps[0])!.Profile?.Key ?? "made by the script"}.");
        }

        internal static void SetChannels(Node character, uint channels)
        {
            foreach (var node in Renderers(character)) node.MeshRenderer!.LightChannels = channels;
        }

        private static IEnumerable<Node> Renderers(Node node) =>
            (node.MeshRenderer is null ? Enumerable.Empty<Node>() : [node]).Concat(node.Children.SelectMany(Renderers));
    }

    private void ProfilesKeyDown(Key key)
    {
        if (key == Key.Number8) _profileDemo.SwapChannels();
        if (key == Key.Number9) _profileDemo.ShiftProfiles();
    }
}
