using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>A wall of saturated glowing swatches behind the yard, seen once through each tone curve. <see cref="ToneCurveDemo"/> builds it and owns its key.</summary>
internal sealed partial class PostScene
{
    private ToneCurveDemo _curves = null!;

    private void AddToneCurves() =>
        _curves = _runtime.App.AddBehaviour<ToneCurveDemo>(Scene.Root.Add(new Node("Tone curves") { Transform = { Position = new(0, 1.8f, 90) } }));
}

/// <summary>
/// The tone curves side by side, from script: one orthographic view per <see cref="ToneMapping"/> value, each with its own
/// <see cref="View.PostProcessing"/>, over the same swatches. Every row is a hue and every column is four times as bright as
/// the one before. B shows and hides them.
/// </summary>
internal sealed class ToneCurveDemo : KeyScript
{
    private static readonly Vector3[] Hues =
        [new(1, 0.01f, 0.01f), new(1, 0.25f, 0.01f), new(1, 0.8f, 0.01f), new(0.01f, 1, 0.05f), new(0.01f, 0.8f, 1), new(0.02f, 0.04f, 1), new(1, 0.02f, 0.8f), new(1, 1, 1)];
    private static readonly float[] Brightness = [0.25f, 1, 4, 16];
    private static readonly ToneMapping[] Curves = Enum.GetValues<ToneMapping>();

    private readonly List<View> _views = [];
    private Mesh _tile = null!;

    public bool IsShown => _views.Count > 0;

    public override void Start()
    {
        _tile = Mesh.Create(App.Graphics, MeshData.Plane());
        Add("Backing", Vector3.Zero, new(0, 0, -0.1f), new(12));
        for (var row = 0; row < Hues.Length; row++)
        for (var column = 0; column < Brightness.Length; column++)
            Add($"Swatch {row} {column}", Hues[row] * Brightness[column], new((column - 1.5f) * 0.42f, 0.1f + (3.5f - row) * 0.52f, 0), new(0.38f, 0.48f));

        // Toon shading of black adds no light of its own, so each tile shows exactly its emission.
        void Add(string name, Vector3 emission, Vector3 position, Vector2 size)
        {
            var material = App.CreateMaterial(new(0, 0, 0, 1));
            material.ShadingModel = ShadingModel.Toon;
            material.ToonSpecularStrength = material.ToonRimStrength = 0;
            material.EmissiveColor = emission;
            var node = Node.Add(new Node(name, _tile, material));
            node.Transform.Position = position;
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            node.Transform.Scale = new(size.X, 1, size.Y);
        }
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.B)) Show(!IsShown);
        for (var i = 0; i < _views.Count; i++)
        {
            var size = App.Canvas.Size;
            App.Canvas.DrawText($"{Curves[i]}", new(size.X * i / _views.Count + 14, 12), 20, Vector4.One);
        }
    }

    public void Show(bool shown)
    {
        foreach (var view in _views) Scene.Views.Remove(view);
        _views.Clear();
        if (!shown) return;
        var centre = Node.Transform.Position;
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 2.5f, Position = centre + new Vector3(0, 0, 8) };
        camera.LookAt(centre);
        for (var i = 0; i < Curves.Length; i++)
        {
            var left = i / (float)Curves.Length;
            _views.Add(new View(camera)
            {
                Viewport = new(left, 0, MathF.Min(1f / Curves.Length, 1 - left), 1), Order = i,
                PostProcessing = new() { ToneMapping = Curves[i], Fxaa = false }, Exposure = 1, BloomStrength = 0, GodRayStrength = 0, LensFlareStrength = 0,
            });
            Scene.Views.Add(_views[i]);
        }
        Log.Info($"Tone curve demo: Behaviour shows {string.Join(", ", Curves)} side by side.");
    }

    public override void Stop()
    {
        Show(false);
        _tile.Dispose();
    }
}
