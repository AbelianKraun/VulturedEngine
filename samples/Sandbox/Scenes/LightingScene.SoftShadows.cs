using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The soft-shadow station: a spot light and a rectangular area light over the same kinds of props, each with a shadow
/// map. The edge of a shadow is sharp where a prop touches the floor and widens with the distance from it. O steps both
/// lights through soft shadows, hard shadows and none; M changes the number of samples.
/// </summary>
internal sealed partial class LightingScene
{
    private SoftShadowDemo _softShadows = null!;

    private void BuildSoftShadows(Vector3 o)
    {
        var plaster = Paint(new(0.62f, 0.60f, 0.57f, 1), roughness: 0.93f);
        var wood = Paint(new(0.42f, 0.25f, 0.13f, 1), roughness: 0.7f);
        var ceramic = Paint(new(0.80f, 0.78f, 0.74f, 1), roughness: 0.55f);
        var metal = Paint(new(0.2f, 0.21f, 0.23f, 1), metallic: 0.5f, roughness: 0.45f);
        Add("Studio floor", Shared.Cube, plaster, o + new Vector3(0, -0.02f, 0), new(11, 0.1f, 7.4f));
        Add("Studio wall", Shared.Cube, plaster, o + new Vector3(0, 1.9f, -3.6f), new(11, 3.8f, 0.2f));
        Add("Studio divider", Shared.Cube, plaster, o + new Vector3(0, 1.1f, -1.2f), new(0.16f, 2.2f, 4.7f));

        foreach (var x in new[] { -2.8f, 2.8f })
        {
            Add("Post", Shared.Cube, wood, o + new Vector3(x - 1.1f, 0.93f, -0.4f), new(0.12f, 1.8f, 0.12f));
            Add("Ball", Shared.Sphere, ceramic, o + new Vector3(x + 0.1f, 0.38f, 0.5f), new Vector3(0.7f));
            Add("Block", Shared.Cube, wood, o + new Vector3(x + 1.2f, 0.33f, -0.6f), new Vector3(0.6f)).Transform.Rotation =
                Quaternion.CreateFromYawPitchRoll(0.5f, 0, 0);
            for (var i = 0; i < 5; i++)
                Add("Grille bar", Shared.Cube, metal, o + new Vector3(x - 0.5f + i * 0.25f, 1.35f, -1.4f), new(0.05f, 0.05f, 1.3f));
        }

        var spotPosition = o + new Vector3(-4.4f, 3.5f, 1.4f);
        var spot = Scene.CreateSpotLight("Studio spot", spotPosition, o + new Vector3(-2.6f, 0.2f, -0.5f) - spotPosition, new()
        {
            Color = new(1f, 0.82f, 0.6f), Intensity = 75, Range = 11, InnerAngle = 0.5f, OuterAngle = 0.72f,
            CastShadows = true, ShadowResolution = PointShadowResolution.High, ShadowSoftness = 0.12f,
        });
        var center = o + new Vector3(4.3f, 3.1f, 1.2f);
        var panel = FacingRect(center, o + new Vector3(2.6f, 0.2f, -0.5f), 0.45f, 0.3f, new(0.6f, 0.78f, 1f), intensity: 34, range: 11);
        panel.Name = "Studio panel";
        panel.Components = panel.Components! with
        {
            AreaLight = panel.Components.AreaLight! with { CastShadows = true, ShadowResolution = PointShadowResolution.High },
        };
        _softShadows = _runtime.App.AddBehaviour<SoftShadowDemo>(spot);
        _softShadows.Panel = panel;
    }

    /// <summary>Changes the shadows of two lights at runtime, and the scene's sample count, through App and Scene only.</summary>
    internal sealed class SoftShadowDemo : Behaviour
    {
        private static readonly string[] Modes = ["soft", "hard", "off"];
        private int _mode;
        private float _spotSoftness;

        public Node Panel { get; set; } = null!;
        public string Mode => Modes[_mode];

        public override void Start() => _spotSoftness = App.GetLight(Node)!.ShadowSoftness;

        public void NextMode()
        {
            _mode = (_mode + 1) % Modes.Length;
            var spot = App.GetLight(Node)!;
            var panel = App.GetLight(Panel)!;
            spot.CastShadows = panel.CastShadows = Mode != "off";
            spot.ShadowSoftness = Mode == "soft" ? _spotSoftness : 0;
            panel.ShadowSoftness = Mode == "soft" ? 1 : 0; // The size of the panel itself.
            Log.Info($"Soft shadow demo: shadows {Mode}.");
        }

        public void NextQuality()
        {
            var rendering = Scene.Rendering;
            rendering.SoftShadowQuality = (SoftShadowQuality)(((int)rendering.SoftShadowQuality + 1) % 3);
            Log.Info($"Soft shadow demo: {rendering.SoftShadowQuality} quality.");
        }
    }

    private void SoftShadowsKeyDown(Key key)
    {
        if (key == Key.O) _softShadows.NextMode();
        if (key == Key.M) _softShadows.NextQuality();
    }
}
