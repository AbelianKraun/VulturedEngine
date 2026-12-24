using System.Numerics;

namespace Vultured;

/// <summary>
/// A scene's wind, <see cref="Scene.Wind"/>: a global one, which the weather drives while the scene has weather, and the Wind
/// zone components. Of scenes loaded together the active one gives the global wind, and all of them their zones.
/// Zones count as they stood when the frame, the physics step or the drawing began.
/// </summary>
public sealed class SceneWind : IWind
{
    private readonly Scene _scene;
    private WindSettings _settings = new();
    private WindZone[] _zones = [];
    private int _count;
    // The nodes of this scene with a zone or with water that follows the wind, found again when any node changes.
    private readonly List<Node> _sources = [];
    private long _sourcesAt = -1;
    private float _gustPhase, _eddyPhase;

    internal SceneWind(Scene scene) => _scene = scene;

    /// <summary>Gusts and turbulence of the global wind. Saved with the scene.</summary>
    public WindSettings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            _settings = value;
        }
    }

    /// <summary>
    /// The scene's own global wind in m/s along world X and Z, the same value as <see cref="Lighting.WindVelocity"/>.
    /// The clouds, fog and ocean take it without gusts. Weather replaces it, see <see cref="Mean"/>.
    /// </summary>
    public Vector2 Velocity
    {
        get => _scene.Lighting.WindVelocity;
        set
        {
            if (!float.IsFinite(value.LengthSquared())) throw new ArgumentException("The wind velocity must be finite.");
            _scene.Lighting = _scene.Lighting with { WindVelocity = value };
        }
    }

    /// <summary>The global wind in m/s without gusts: the weather's where the main camera is, or <see cref="Velocity"/> in a scene without weather.</summary>
    public Vector3 Mean
    {
        get
        {
            var scene = Lead._scene;
            var wind = scene.Weather?.View.Wind ?? scene.Lighting.WindVelocity;
            return new(wind.X, 0, wind.Y);
        }
    }

    /// <summary>Draws arrows for one frame at a time where the wind blows, longer and redder with its speed. Desktop only, not saved.</summary>
    public bool ShowArrows { get; set; }

    /// <inheritdoc/>
    public Vector3 At(Vector3 position, uint layers = uint.MaxValue, bool global = true)
    {
        var lead = Lead;
        var wind = global ? WindMath.Global(lead.Mean, lead.Gusts, position) : Vector3.Zero;
        var zones = lead._zones;
        for (var index = 0; index < lead._count; index++)
            if ((zones[index].LayerMask & layers) != 0) wind += WindMath.Velocity(zones[index].Source, position);
        return wind;
    }

    // The scene that answers for all loaded ones.
    private SceneWind Lead => _scene.LoadedWith is [var active, ..] ? active.Wind : this;

    /// <summary>
    /// Draws the wind for one frame: arrows through every zone near <paramref name="camera"/>, and a level grid of them ahead
    /// of it for the global wind.
    /// </summary>
    internal void DrawArrows(Camera camera)
    {
        const int steps = 4;
        const float spacing = 2, far = 80;
        foreach (var zone in Zones)
        {
            if (Vector3.Distance(zone.Node.WorldMatrix.Translation, camera.Position) - zone.Reach > far) continue;
            var half = zone.Half;
            for (var x = 0; x <= steps; x++)
            for (var y = 0; y <= steps; y++)
            for (var z = 0; z <= steps; z++)
            {
                var at = Vector3.Transform((new Vector3(x, y, z) * (2f / steps) - Vector3.One) * 0.95f * half, zone.Node.WorldMatrix);
                if (zone.WeightAt(at) > 0) DrawArrow(at);
            }
        }
        var center = camera.Position + camera.Forward * 14;
        for (var x = -5; x <= 5; x++)
        for (var z = -5; z <= 5; z++)
            DrawArrow(new((MathF.Round(center.X / spacing) + x) * spacing, MathF.Round(center.Y), (MathF.Round(center.Z / spacing) + z) * spacing));
    }

    private void DrawArrow(Vector3 from)
    {
        var wind = At(from);
        var speed = wind.Length();
        if (speed < 0.05f) return;
        var way = wind / speed * MathF.Min(0.15f + speed * 0.09f, 1.6f);
        // Blue in a breeze over green to red in a storm.
        var heat = Math.Clamp(speed / 16, 0, 1);
        var color = heat < 0.5f ? Vector4.Lerp(DebugColors.Blue, DebugColors.Green, heat * 2) : Vector4.Lerp(DebugColors.Green, DebugColors.Red, heat * 2 - 1);
        var side = Vector3.Cross(way, MathF.Abs(way.Y) < 0.9f * way.Length() ? Vector3.UnitY : Vector3.UnitX);
        var barb = Vector3.Normalize(side) * (way.Length() * 0.15f);
        var tip = from + way;
        DebugDraw.Line(from, tip, color);
        DebugDraw.Line(tip, tip - way * 0.25f + barb, color);
        DebugDraw.Line(tip, tip - way * 0.25f - barb, color);
    }

    /// <summary>Gustiness, gust phase, turbulence and turbulence phase of the global wind, as wind.glsl reads them.</summary>
    internal Vector4 Gusts => new(Math.Min(1, _settings.Gustiness + (_scene.Weather?.View.Gustiness ?? 0)), _gustPhase, _settings.Turbulence, _eddyPhase);

    internal ReadOnlySpan<WindZone> Zones => Lead._zones.AsSpan(0, Lead._count);

    /// <summary>Moves the gusts on. The host calls it once a frame on the active scene, before the scripts.</summary>
    internal void Advance(float seconds)
    {
        _gustPhase = WindMath.AdvanceGust(_gustPhase, _settings.GustFrequency, seconds);
        _eddyPhase = WindMath.AdvanceEddies(_eddyPhase, seconds);
        foreach (var zone in Zones) zone.Advance(seconds);
        Refresh();
    }

    /// <summary>Collects the visible zones of the loaded scenes as they stand now.</summary>
    internal void Refresh()
    {
        var lead = Lead;
        lead._count = 0;
        if (_scene.LoadedWith is { } scenes)
            for (var index = 0; index < scenes.Count; index++) lead.Collect(scenes[index].Wind);
        else lead.Collect(this);
        Array.Clear(lead._zones, lead._count, lead._zones.Length - lead._count);
    }

    private void Collect(SceneWind scene)
    {
        foreach (var node in scene.Sources())
        {
            if (!node.VisibleInHierarchy) continue;
            if (node.Runtime.WindZone is { } zone && zone.Refresh())
            {
                if (_count == _zones.Length) Array.Resize(ref _zones, Math.Max(4, _count * 2));
                _zones[_count++] = zone;
            }
            if (node.Components?.Water is { FollowWind: true } && node.Runtime.Water is { } water) water.Wind = this;
        }
    }

    private List<Node> Sources()
    {
        if (_sourcesAt == Node.Edits) return _sources;
        _sourcesAt = Node.Edits;
        _sources.Clear();
        Find(_scene.Root);
        return _sources;

        void Find(Node node)
        {
            if (node.Components is { WindZone: not null } or { Water.FollowWind: true }) _sources.Add(node);
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Find(children[index]);
        }
    }

    /// <summary>Writes the zones nearest to <paramref name="eye"/> that act on <paramref name="layers"/> for the shaders. Returns how many.</summary>
    internal int Fill(Vector3 eye, uint layers, Span<WindSource> target)
    {
        Span<float> distances = stackalloc float[target.Length];
        var count = 0;
        foreach (var zone in Zones)
        {
            if ((zone.LayerMask & layers) == 0) continue;
            var source = zone.Source;
            var distance = Vector3.Distance(source.Center.AsVector3(), eye) - zone.Reach;
            var at = count;
            while (at > 0 && distances[at - 1] > distance) at--;
            if (at == target.Length) continue;
            if (count < target.Length) count++;
            // The farthest one drops out of a full list.
            for (var index = count - 1; index > at; index--) (target[index], distances[index]) = (target[index - 1], distances[index - 1]);
            (target[at], distances[at]) = (source, distance);
        }
        return count;
    }

    internal void Clear()
    {
        _settings = new();
        _gustPhase = _eddyPhase = 0;
        ShowArrows = false;
        Array.Clear(_zones);
        _count = 0;
    }
}

public sealed partial class Scene
{
    private SceneWind? _wind;

    /// <summary>The wind that moves grass, plants, cloth, particles, clouds and fog. <see cref="SceneWind.At"/> reads it at a point.</summary>
    public SceneWind Wind => _wind ??= new(this);

    /// <summary>
    /// Adds a node with a Wind zone under <see cref="Root"/>. Move, turn or hide the node to move or switch it off, and remove
    /// it to remove the zone; <c>App.GetWindZone(node)</c> changes its settings.
    /// </summary>
    public Node CreateWindZone(string name, Vector3 position, WindZoneSettings settings)
    {
        settings.Validate();
        return Root.Add(Placed(name, position, Quaternion.Identity, new() { WindZone = settings }));
    }
}
