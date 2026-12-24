using System.Numerics;
using Vultured;
using Silk.NET.Input;
using Silk.NET.Vulkan;
using StbImageSharp;

/// <summary>
/// The texture hall, off to the right of the levels of detail (G flies there): twelve pictures of 1024 texels that together
/// need three times the memory they are given. The mip level each one has is printed above it. <see cref="TextureHall"/> steers
/// the streaming.
/// </summary>
internal sealed partial class SurfacesScene
{
    internal const int HallTexels = 1024;
    private const int HallPictures = 12;
    private static readonly Vector3 HallOrigin = new(40, 0, 90);
    private static readonly Vector3 HallCamera = HallOrigin + new Vector3(0, 1.8f, 0);
    private readonly Dictionary<string, byte[]> _hallFiles = new(StringComparer.Ordinal);
    private TextureHall? _hall;
    private bool _hallView;

    /// <summary>Paints and hangs the pictures the first time the hall is opened: the other stations do not need their memory.</summary>
    private void AddTextureHall()
    {
        var node = Scene.Root.Add(new Node("Texture hall"));
        node.Transform.Position = HallOrigin;
        var wall = Paint(new(0.55f, 0.54f, 0.5f, 1), roughness: 0.9f);
        var length = HallPictures / 2 * TextureHall.Spacing + 6;
        AddHallPart("Hall floor", wall, new(length / 2 - 3, -0.05f, 0), new(length, 0.1f, 7));
        AddHallPart("Hall left wall", wall, new(length / 2 - 3, 1.9f, -3.1f), new(length, 3.8f, 0.1f));
        AddHallPart("Hall right wall", wall, new(length / 2 - 3, 1.9f, 3.1f), new(length, 3.8f, 0.1f));

        var pictures = new byte[HallPictures][];
        Parallel.For(0, HallPictures, index =>
        {
            using var file = new MemoryStream();
            CookedTexture.Write(file, HallPicture(index), Format.R8G8B8A8Srgb);
            pictures[index] = file.ToArray();
        });
        var quad = Own(Mesh.Create(Device, MeshData.Plane(2.8f)));
        for (var index = 0; index < HallPictures; index++)
        {
            _hallFiles[$"hall{index}.ktx2"] = pictures[index];
            var side = index % 2 == 0 ? -1 : 1;
            var picture = node.Add(new Node($"hall{index}.ktx2", quad, null));
            picture.Transform.Position = new(3 + index / 2 * TextureHall.Spacing, 1.9f, side * 3.03f);
            // The plane faces up; stood on its edge it faces the middle of the hall.
            picture.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -side * MathF.PI / 2);
        }
        _hall = _runtime.App.AddBehaviour<TextureHall>(node);

        void AddHallPart(string name, Material material, Vector3 position, Vector3 scale) =>
            Add(name, Shared.Cube, material, HallOrigin + position, scale);
    }

    private void SetHallView(bool on)
    {
        if (on == _hallView) return;
        if (on)
        {
            SetComparisonView(false);
            SetLayersView(false);
            SetLodsView(false);
            if (_hall is null) AddTextureHall();
        }
        _hallView = on;
        _hall!.Active = on;
        if (on) PlaceCamera(HallCamera, HallCamera + Vector3.UnitX);
        else PlaceOverviewCamera();
    }

    private void DrawHall()
    {
        foreach (var picture in _hall!.Node.Children)
        {
            var place = HallOrigin + picture.Transform.Position;
            if (Vector3.Distance(place, Scene.MainCamera.Position) < 22) DrawWorldLabel(_hall.Label(picture), place + new Vector3(0, 1.62f, 0), 13);
        }
        DrawHint(_hall.Hint);
    }

    /// <summary>Rings, a grid and fine lines that turn to grey in a blurred level, in a colour of their own.</summary>
    private static ImageResult HallPicture(int index)
    {
        var data = new byte[HallTexels * HallTexels * 4];
        var hue = index * MathF.Tau / HallPictures;
        var tint = new Vector3(0.55f + 0.4f * MathF.Cos(hue), 0.55f + 0.4f * MathF.Cos(hue - 2.1f), 0.55f + 0.4f * MathF.Cos(hue + 2.1f));
        for (var y = 0; y < HallTexels; y++)
            for (var x = 0; x < HallTexels; x++)
            {
                var from = new Vector2(x, y) - new Vector2(HallTexels / 2);
                var ring = 0.5f + 0.5f * MathF.Sin(from.Length() * (0.08f + index * 0.01f));
                var color = Vector3.Lerp(tint * 0.35f, tint, ring);
                if (x % 128 < 4 || y % 128 < 4) color = new(0.95f);
                else if ((x / 128 + y / 128) % 2 == 0 && x % 4 < 2) color *= 0.45f;
                var at = (y * HallTexels + x) * 4;
                (data[at], data[at + 1], data[at + 2], data[at + 3]) = ((byte)(color.X * 255), (byte)(color.Y * 255), (byte)(color.Z * 255), 255);
            }
        return new ImageResult { Width = HallTexels, Height = HallTexels, Comp = ColorComponents.RedGreenBlueAlpha, SourceComp = ColorComponents.RedGreenBlueAlpha, Data = data };
    }
}

/// <summary>
/// Example script for texture streaming. While the hall is open it gives the pictures 20 MiB. B changes that, O asks for all of
/// the last picture and lets it go again, J prefetches the far end and jumps there once it is sharp, and V colours the picture
/// by loaded against wanted mip level.
/// </summary>
internal sealed class TextureHall : KeyScript
{
    internal const float Spacing = 4.2f;
    private const long MiB = 1 << 20;
    private static readonly long[] Budgets = [20 * MiB, 6 * MiB, 200 * MiB];
    private readonly Dictionary<Node, Texture> _pictures = [];
    private TextureRequest? _request;
    private int _budget;
    private bool _active, _jumping, _atEnd;
    private string _seen = "";

    public bool Active
    {
        get => _active;
        set
        {
            if (value == _active) return;
            _active = value;
            if (value) return;
            // The rest of the game goes back to the budget of its quality tier.
            App.Textures.ResetBudget();
            _request?.Dispose();
            _request = null;
            Scene.Rendering.DebugView = DebugView.Lit;
        }
    }

    public string Hint => FormattableString.Invariant(
        $"G Yard view   B Budget ({Budgets[_budget] / MiB} MiB)   O {(_request is null ? "Request" : "Release")} the last picture   J Prefetch and jump   V Colour by level   {Usage()}");

    public string Label(Node picture)
    {
        var loaded = Residency(picture);
        return $"Mip {loaded.Loaded} of {loaded.Wanted} wanted, {SurfacesScene.HallTexels >> loaded.Loaded} px";
    }

    public override void Start()
    {
        foreach (var picture in Node.Children)
        {
            var texture = _pictures[picture] = App.LoadTexture(picture.Name);
            picture.MeshRenderer!.Material = App.CreateMaterial(Vector4.One, texture);
            picture.MeshRenderer.Material.Roughness = 0.8f;
        }
    }

    public override void Update(Time time)
    {
        if (!Active) return;
        var textures = App.Textures;
        if (Pressed(Key.B)) _budget = (_budget + 1) % Budgets.Length;
        // The budget counts the textures that stay whole too, and this is about the pictures.
        textures.Budget = textures.Used - textures.Streamed + Budgets[_budget];
        if (Pressed(Key.O))
        {
            if (_request is null) _request = textures.Request(_pictures[Node.Children[^1]]);
            else
            {
                _request.Dispose();
                _request = null;
            }
        }
        if (Pressed(Key.J) && !_jumping) _ = Jump();
        if (Pressed(Key.V))
            Scene.Rendering.DebugView = Scene.Rendering.DebugView == DebugView.TextureStreaming ? DebugView.Lit : DebugView.TextureStreaming;
    }

    // The levels are chosen after the scripts of a frame, so this reads those of the frame before.
    public override void LateUpdate(Time time)
    {
        if (!Active) return;
        var levels = string.Join(' ', Node.Children.Select(picture => Residency(picture).Loaded));
        if (levels == _seen) return;
        _seen = levels;
        Log.Info($"Texture hall demo: levels {levels}, {Usage()}.");
    }

    public override void Stop()
    {
        if (Active) Active = false;
        foreach (var (picture, texture) in _pictures)
        {
            picture.MeshRenderer!.Material = null;
            texture.Dispose();
        }
    }

    private async Task Jump()
    {
        _jumping = true;
        _atEnd = !_atEnd;
        var position = Node.Transform.Position + new Vector3(_atEnd ? (Node.Children.Count / 2 - 2) * Spacing : 0, 1.8f, 0);
        App.Textures.Prefetch(position, Vector3.UnitX);
        var sharp = await App.Textures.WaitUntilSharp(seconds: 2);
        Scene.MainCamera.Position = position;
        Scene.MainCamera.LookAt(position + Vector3.UnitX);
        Log.Info($"Texture hall demo: jumped to the {(_atEnd ? "far end" : "entrance")}, {(sharp ? "sharp" : "still loading")}.");
        _jumping = false;
    }

    private string Usage() => FormattableString.Invariant(
        $"{App.Textures.Streamed / (double)MiB:F1} of {Budgets[_budget] / MiB} MiB, {App.Textures.StreamedCount} streamed");

    private TextureResidency Residency(Node picture)
    {
        var key = _pictures[picture].Key;
        foreach (var texture in App.Textures.List())
            if (texture.Key == key) return texture;
        return default;
    }
}
