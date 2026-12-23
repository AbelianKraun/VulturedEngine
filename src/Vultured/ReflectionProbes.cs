using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The runtime half of the Reflection probe component, from <c>App.GetReflectionProbe(node)</c>. It exists while the node
/// has <see cref="NodeComponents.ReflectionProbe"/> settings. The picture belongs to the node: moving or turning it carries
/// the picture along, and <see cref="Capture"/> takes a new one from where it stands.
/// </summary>
public sealed class ReflectionProbe
{
    private ReflectionProbeSettings? _checked;
    private bool _valid;
    private ReflectionBake? _bake;

    internal ReflectionProbe(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>
    /// The component's settings on the node. Assign a changed copy, <c>probe.Settings = probe.Settings with { Intensity = 0.5f }</c>,
    /// to change the probe. Another resolution, layer mask or distance also takes a new picture.
    /// </summary>
    public ReflectionProbeSettings Settings
    {
        get => Node.Components?.ReflectionProbe ?? _checked ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { ReflectionProbe = value };
        }
    }

    /// <summary>Whether surfaces reflect the probe. Until its first picture they reflect the sky.</summary>
    public bool HasPicture { get; internal set; }

    /// <summary>Pictures taken since the probe exists, without the baked one.</summary>
    public int CaptureCount { get; private set; }

    /// <summary>
    /// Takes a new picture over the next frames, as <see cref="SceneRendering.ReflectionProbeFaceBudget"/> allows, whatever
    /// the mode. The old one stays until it is complete. The browser cannot take pictures and keeps the baked one.
    /// </summary>
    public void Capture() => Requested = true;

    /// <summary>
    /// How much the probe counts for a surface at a world position, before other probes: 1 inside its volume, falling
    /// linearly to 0 over the blend distance outside it.
    /// </summary>
    public float WeightAt(Vector3 position) =>
        Refresh() is { } settings && Place(settings) is { } placed ? placed.Weight(position) : 0;

    internal bool Requested { get; set; }
    /// <summary>When the last picture was completed, on the renderer's clock.</summary>
    internal double CapturedAt { get; private set; } = double.NegativeInfinity;
    /// <summary>The baked picture to show, until the renderer has taken it.</summary>
    internal ReflectionPicture? Baked { get; set; }
    /// <summary>Which cube of the renderer's array holds the picture, and its resolution.</summary>
    internal int Layer { get; set; } = -1;
    internal int PictureSize { get; set; }

    internal void Completed(double now)
    {
        // Metal in the first picture reflected nothing of its own room, so a second one follows.
        if (!HasPicture) Requested = true;
        HasPicture = true;
        CapturedAt = now;
        CaptureCount++;
    }

    /// <summary>Starts over without the current picture or the baked one, so that nothing old is left in a new bake.</summary>
    internal void Retake() => (HasPicture, Requested, Baked) = (false, false, null);

    /// <summary>Goes back to the baked picture, if the scene has one, after a <see cref="Retake"/> that came to nothing.</summary>
    internal void Restore() => _bake = null;

    /// <summary>Forgets the picture with the GPU memory that held it.</summary>
    internal void Release()
    {
        (Layer, PictureSize, HasPicture, _bake, Baked) = (-1, 0, false, null, null);
        CapturedAt = double.NegativeInfinity;
    }

    /// <summary>Looks the probe up in its scene's bake when that changes.</summary>
    internal void UseBake(ReflectionBake? bake)
    {
        if (ReferenceEquals(bake, _bake)) return;
        _bake = bake;
        Baked = bake?.Find(BakeIds.Of(Node));
    }

    /// <summary>The settings, or null when they are not valid, which logs once.</summary>
    internal ReflectionProbeSettings? Refresh()
    {
        if (Node.Components?.ReflectionProbe is not { } settings) return null;
        if (!ReferenceEquals(settings, _checked))
        {
            if (_checked is { } before && settings.PicturesDiffer(before)) Requested = true;
            _checked = settings;
            try
            {
                settings.Validate();
                _valid = true;
            }
            catch (ArgumentException error)
            {
                _valid = false;
                Log.Write(LogLevel.Warning, $"Reflection probe on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
            }
        }
        return _valid ? settings : null;
    }

    /// <summary>The probe as the shaders read it, or null for a node scaled to nothing.</summary>
    internal GpuReflectionProbe? Place(ReflectionProbeSettings settings) => GpuReflectionProbe.Create(settings, Node.WorldMatrix);
}

/// <summary>
/// ReflectionProbe in reflection_probes.glsl and mesh.wgsl. Lengths are in metres along the node's axes, from the node;
/// the picture's faces follow the same axes.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuReflectionProbe
{
    /// <summary>The node's unit axes in the world, and minus the node's position along each.</summary>
    public Vector4 AxisX, AxisY, AxisZ;
    /// <summary>Centre of the influence volume, and the blend distance.</summary>
    public Vector4 Center;
    /// <summary>Half the box, or the radius in x with w = 1 for a sphere.</summary>
    public Vector4 Extent;
    /// <summary>The projection box; w = 1 while it is used.</summary>
    public Vector4 BoxMin;
    /// <summary>w = the intensity.</summary>
    public Vector4 BoxMax;
    /// <summary>The cube in the array, the mip where the picture starts and how many follow it.</summary>
    public Vector4 Picture;

    /// <summary>Surfaces on the boundary, such as the walls of a room, count as inside.</summary>
    public const float Tolerance = 0.01f;

    internal static GpuReflectionProbe? Create(ReflectionProbeSettings settings, Matrix4x4 world)
    {
        Vector3 x = new(world.M11, world.M12, world.M13), y = new(world.M21, world.M22, world.M23), z = new(world.M31, world.M32, world.M33);
        var scale = new Vector3(x.Length(), y.Length(), z.Length());
        if (!(MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) > 1e-6f)) return null;
        x /= scale.X;
        z -= Vector3.Dot(z, x) * x;
        // A mirrored or skewed node still gets a right-handed frame, which the capture cameras need.
        z = Vector3.Normalize(z);
        y = Vector3.Cross(z, x);
        var center = Along(settings.Offset);
        var sphere = settings.Shape == ReflectionProbeShape.Sphere;
        var extent = sphere ? new Vector3(settings.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z))) : settings.Size * scale * 0.5f;
        var (boxCenter, half) = settings.ProjectionSize == Vector3.Zero
            ? (center, extent) : (Along(settings.ProjectionOffset), settings.ProjectionSize * scale * 0.5f);
        var position = world.Translation;
        return new GpuReflectionProbe
        {
            AxisX = new(x, -Vector3.Dot(x, position)), AxisY = new(y, -Vector3.Dot(y, position)), AxisZ = new(z, -Vector3.Dot(z, position)),
            Center = new(center, settings.BlendDistance), Extent = new(extent, sphere ? 1 : 0),
            BoxMin = new(boxCenter - half, settings.BoxProjection ? 1 : 0), BoxMax = new(boxCenter + half, settings.Intensity),
        };

        // An axis of a mirrored node may point away from the frame's.
        Vector3 Along(Vector3 offset)
        {
            var placed = Vector3.TransformNormal(offset, world);
            return new(Vector3.Dot(placed, x), Vector3.Dot(placed, y), Vector3.Dot(placed, z));
        }
    }

    /// <summary>World to the probe's frame; probeLocal in the shaders.</summary>
    internal readonly Vector3 Local(Vector3 position, float w = 1) =>
        new(Vector4.Dot(AxisX, new(position, w)), Vector4.Dot(AxisY, new(position, w)), Vector4.Dot(AxisZ, new(position, w)));

    /// <summary>probeWeight in the shaders.</summary>
    internal readonly float Weight(Vector3 position)
    {
        var local = Local(position) - Center.AsVector3();
        var outside = (Extent.W > 0 ? local.Length() - Extent.X
            : Vector3.Max(Vector3.Abs(local) - Extent.AsVector3(), Vector3.Zero).Length()) - Tolerance;
        return outside <= 0 ? 1 : outside < Center.W ? 1 - outside / Center.W : 0;
    }

    /// <summary>probeDirection in the shaders: where in the picture a reflection from <paramref name="position"/> along <paramref name="direction"/> looks.</summary>
    internal readonly Vector3 Direction(Vector3 position, Vector3 direction)
    {
        var along = Local(direction, 0);
        if (BoxMin.W == 0) return along;
        Vector3 min = BoxMin.AsVector3(), max = BoxMax.AsVector3();
        var start = Vector3.Clamp(Local(position), min, max);
        var reach = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
            if (MathF.Abs(along[axis]) > 1e-6f)
                reach = MathF.Min(reach, ((along[axis] > 0 ? max[axis] : min[axis]) - start[axis]) / along[axis]);
        var hit = start + along * reach;
        return hit.LengthSquared() > 1e-8f ? hit : along;
    }

    /// <summary>Radius around the node beyond which the probe counts for nothing.</summary>
    internal readonly float Reach => Center.AsVector3().Length() + (Extent.W > 0 ? Extent.X : Extent.AsVector3().Length()) + Center.W + Tolerance;
}

/// <summary>How much one probe adds to what a surface at a point reflects.</summary>
public readonly record struct ReflectionProbeWeight(ReflectionProbe Probe, float Weight);

/// <summary>The Reflection probes of the loaded scenes, in the order surfaces read them.</summary>
internal sealed class ReflectionProbes
{
    /// <summary>Probes one view can read; the nearest are kept. Matches the array in reflection_probes.glsl and mesh.wgsl.</summary>
    internal const int MaxVisible = 16;

    internal readonly record struct Item(ReflectionProbe Probe, ReflectionProbeSettings Settings, GpuReflectionProbe Placed, float Volume);

    private readonly List<Item> _items = [];
    private readonly List<(float Distance, int Index)> _nearest = [];
    private readonly HashSet<ReflectionProbe> _all = [];

    /// <summary>The visible probes with valid settings: priority down, then volume up, then hierarchy order.</summary>
    internal List<Item> Items => _items;

    /// <summary>Whether a visible probe takes new pictures on its own.</summary>
    internal bool AnyRealtime { get; private set; }

    /// <summary>Whether a loaded scene still has the probe, visible or not.</summary>
    internal bool Contains(ReflectionProbe probe) => _all.Contains(probe);

    internal ReflectionProbes Refresh(IReadOnlyList<Scene> scenes)
    {
        _items.Clear();
        _all.Clear();
        AnyRealtime = false;
        foreach (var scene in scenes) Visit(scene.Root, scene, true);
        return this;
    }

    private void Visit(Node node, Scene scene, bool visible)
    {
        visible &= node.Visible;
        if (node.Runtime.ReflectionProbe is { } probe)
        {
            _all.Add(probe);
            probe.UseBake(scene.Reflections);
            if (visible && probe.Refresh() is { } settings && probe.Place(settings) is { } placed)
            {
                var half = placed.Extent;
                var volume = half.W > 0 ? MathF.PI * 4 / 3 * half.X * half.X * half.X : 8 * half.X * half.Y * half.Z;
                var item = new Item(probe, settings, placed, volume);
                AnyRealtime |= settings.Mode == ReflectionProbeMode.Realtime;
                var index = _items.Count;
                while (index > 0 && Before(item, _items[index - 1])) index--;
                _items.Insert(index, item);
            }
        }
        foreach (var child in node.Children) Visit(child, scene, visible);
    }

    private static bool Before(in Item a, in Item b) => a.Settings.Priority != b.Settings.Priority
        ? a.Settings.Priority > b.Settings.Priority : a.Volume < b.Volume;

    /// <summary>
    /// The probes a view from <paramref name="eye"/> reads, at most <see cref="MaxVisible"/>. While a probe takes its own
    /// picture, <paramref name="capturing"/>, those still without one reflect black, so that no sky shows in a closed room.
    /// </summary>
    /// <param name="mips">Mip levels of the array that holds the pictures; a smaller picture starts further down.</param>
    internal int Fill(Vector3 eye, int mips, bool capturing, Span<GpuReflectionProbe> target)
    {
        _nearest.Clear();
        for (var i = 0; i < _items.Count; i++)
            if (capturing || _items[i].Probe.HasPicture)
                _nearest.Add((Vector3.Distance(eye, _items[i].Probe.Node.WorldMatrix.Translation) - _items[i].Placed.Reach, i));
        if (_nearest.Count > MaxVisible)
        {
            _nearest.Sort();
            _nearest.RemoveRange(MaxVisible, _nearest.Count - MaxVisible);
            _nearest.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        }
        for (var i = 0; i < _nearest.Count; i++)
        {
            var (probe, _, placed, _) = _items[_nearest[i].Index];
            if (probe.HasPicture)
            {
                var range = BitOperations.Log2((uint)probe.PictureSize);
                placed.Picture = new(probe.Layer, mips - 1 - range, range, 0);
            }
            else placed.BoxMax.W = 0;
            target[i] = placed;
        }
        return _nearest.Count;
    }

    /// <summary>What a surface at <paramref name="position"/> reflects, as reflectedEnvironment in the shaders blends it.</summary>
    internal List<ReflectionProbeWeight> Blend(Vector3 position)
    {
        List<ReflectionProbeWeight> result = [];
        var remaining = 1f;
        foreach (var (probe, _, placed, _) in _items)
        {
            var weight = placed.Weight(position);
            if (weight <= 0) continue;
            result.Add(new(probe, remaining * weight));
            remaining *= 1 - weight;
            if (result.Count == 2 || remaining <= 0) break;
        }
        return result;
    }
}

/// <summary>Which faces of which probe the renderer draws in a frame, one probe at a time.</summary>
internal sealed class ReflectionProbeQueue
{
    internal const int Faces = 6;

    /// <summary>The probe whose picture is being taken, and the next of its faces.</summary>
    internal ReflectionProbe? Current { get; private set; }
    internal int Face { get; private set; }

    /// <summary>
    /// The number of faces of <see cref="Current"/> to draw now. A probe without a picture gets all six at once; new
    /// pictures of the others share <paramref name="budget"/> faces per frame: first the requested ones, then the realtime
    /// one that is due and has waited longest among those that <paramref name="reaches"/> says are in view.
    /// </summary>
    internal int Plan(ReflectionProbes probes, double now, int budget, Func<ReflectionProbes.Item, bool> reaches)
    {
        if (Current is not null && !Shown(probes, Current)) Drop();
        if (Current is null)
        {
            Current = Next(probes, now, budget, reaches);
            Face = 0;
            if (Current is null) return 0;
            Current.Requested = false;
        }
        return Current.HasPicture ? Math.Clamp(budget, 0, Faces - Face) : Faces - Face;
    }

    private static bool Shown(ReflectionProbes probes, ReflectionProbe probe)
    {
        foreach (var item in probes.Items)
            if (item.Probe == probe) return true;
        return false;
    }

    private static ReflectionProbe? Next(ReflectionProbes probes, double now, int budget, Func<ReflectionProbes.Item, bool> reaches)
    {
        ReflectionProbe? requested = null, due = null;
        foreach (var item in probes.Items)
        {
            var probe = item.Probe;
            if (!probe.HasPicture) return probe;
            if (probe.Requested) requested ??= probe;
            // The clock went back when a simulation started over.
            else if (item.Settings is { Mode: ReflectionProbeMode.Realtime, UpdateRate: var rate }
                && (rate <= 0 || now < probe.CapturedAt || now - probe.CapturedAt >= 1 / (double)rate)
                && (due is null || probe.CapturedAt < due.CapturedAt) && reaches(item)) due = probe;
        }
        return budget > 0 ? requested ?? due : null;
    }

    /// <summary>One more face is drawn. True once the picture is complete.</summary>
    internal bool Drawn(double now)
    {
        if (++Face < Faces) return false;
        Current!.Completed(now);
        Drop();
        return true;
    }

    internal void Drop() => (Current, Face) = (null, 0);
}
