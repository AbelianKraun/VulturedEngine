using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What <see cref="TextureStreamer"/> needs of the renderer: how large each texture is seen, and descriptor sets that follow it.</summary>
public sealed unsafe partial class Renderer
{
    /// <summary>A texture in a material's descriptor set whose image changes, and the revision that was written.</summary>
    private readonly record struct StreamedSlot(uint Binding, Texture Texture, int Revision);

    /// <summary>A place something is seen from. <paramref name="Scale"/> is pixels per unit of size at distance 1, or at any with parallel rays.</summary>
    private readonly record struct Eye(Vector3 Position, Vector3 Forward, float Near, float Scale, bool Parallel, float Reach, Frustum Frustum);

    /// <summary>The time a frame may spend measuring meshes it has not seen before. One is measured however long it takes.</summary>
    private const double MeasureMilliseconds = 1;
    private double _measuring;

    private readonly Dictionary<ulong, List<StreamedSlot>> _streamedSlots = [];
    private readonly List<Eye> _eyes = [];

    /// <summary>Writes a texture of a material, which may stream.</summary>
    private void WriteMaterialImage(DescriptorSet set, uint binding, Texture texture)
    {
        WriteImage(set, binding, texture.Sampler, texture.StreamView);
        if (texture.Streaming is null) return;
        if (!_streamedSlots.TryGetValue(set.Handle, out var slots)) _streamedSlots.Add(set.Handle, slots = []);
        slots.Add(new(binding, texture, texture.StreamRevision));
    }

    /// <summary>Gives a material a new descriptor set when a texture in it has other levels now: a frame in flight still reads the old one.</summary>
    private void RefreshStreamed(Material material)
    {
        if (material.ViewImage is not null || !_streamedSlots.TryGetValue(material.DescriptorSet.Handle, out var slots)) return;
        var changed = false;
        foreach (var slot in slots) changed |= slot.Revision != slot.Texture.StreamRevision && !slot.Texture.IsDisposed;
        if (!changed) return;
        var set = AllocateSet(_materialLayout);
        CopyMaterialTextures(material.DescriptorSet, set, slots);
        foreach (var slot in slots) WriteMaterialImage(set, slot.Binding, slot.Texture.IsDisposed ? _whiteTexture : slot.Texture);
        material.ReplaceSet(set);
    }

    private static int Revisions(in MaterialMaps maps) => Of(maps.Albedo) + Of(maps.Normal) + Of(maps.MetallicRoughness) + Of(maps.Occlusion)
        + Of(maps.Emissive) + Of(maps.ClearCoatNormal);

    private static int Of(Texture? texture) => texture?.StreamRevision ?? 0;

    /// <summary>
    /// Finds the mip levels the frame shows and loads or drops levels to match. <paramref name="items"/> are all that could be
    /// drawn: those out of view count for less. Runs before <see cref="PrepareMaterialMaps"/>.
    /// </summary>
    internal void StreamTextures(Camera camera, ReadOnlySpan<View> views, List<RenderItem> items, QualityTier tier)
    {
        var start = Stopwatch.GetTimestamp();
        var streamer = _gd.Streaming;
        var planned = streamer.BeginPlan();
        var measured = true;
        if (planned)
        {
            GatherEyes(camera, views, streamer.Api);
            _measuring = streamer.Api.Synchronous ? double.NegativeInfinity : 0;
            foreach (ref readonly var item in CollectionsMarshal.AsSpan(items))
                measured &= See(item);
        }
        streamer.Update(tier, planned, measured);
        if (streamer.Api.StreamedCount > 0) Timings.Lap("Texture streaming (CPU)", start);
    }

    private void GatherEyes(Camera camera, ReadOnlySpan<View> views, TextureStreaming api)
    {
        _eyes.Clear();
        var (width, height) = (PictureSize.Width * api.PictureScale, PictureSize.Height * api.PictureScale);
        // Views draw in place of the main camera, unless they draw into textures.
        var window = views.IsEmpty;
        foreach (var view in views)
        {
            var size = view.Target is { } target ? new Vector2(target.Width, target.Height) : new Vector2(width, height);
            window |= view.Target is not null;
            AddEye(view.Camera, size.X * view.Viewport.Width, size.Y * view.Viewport.Height);
        }
        if (window) AddEye(camera, width * camera.Viewport.Width, height * camera.Viewport.Height);
        foreach (var place in api.Places)
        {
            var there = new Camera
            {
                Position = place.Position, FieldOfView = camera.FieldOfView, Near = camera.Near, Far = camera.Far,
                Projection = camera.Projection, OrthographicSize = camera.OrthographicSize,
            };
            there.LookAt(place.Position + place.Direction);
            AddEye(there, width * camera.Viewport.Width, height * camera.Viewport.Height);
        }
    }

    private void AddEye(Camera camera, float width, float height)
    {
        if (!(width >= 1 && height >= 1)) return;
        var aspect = width / height;
        var parallel = camera.Projection == ProjectionMode.Orthographic;
        var half = parallel ? camera.OrthographicSize : MathF.Tan(camera.FieldOfView / 2);
        // The distance to a point is longer than its depth, at most by this much in the corners of the picture.
        var reach = parallel ? 1 : 1 / MathF.Sqrt(1 + half * half * (1 + aspect * aspect));
        _eyes.Add(new(camera.Eye, camera.Forward, camera.Near, height / (2 * half), parallel, reach, new Frustum(camera.ViewProjection(aspect))));
    }

    /// <summary>Says how large the item's streamed textures are seen. False when its mesh has to be measured in a later frame.</summary>
    private bool See(in RenderItem item)
    {
        _streamedSlots.TryGetValue(item.Material.DescriptorSet.Handle, out var slots);
        var swapped = item.Swapped?.Maps ?? default;
        if (slots is null && !Streams(swapped)) return true;

        var bounds = item.WorldBounds;
        var closest = 0f; // Pixels per unit of size.
        var turned = 0f;
        foreach (var eye in _eyes)
        {
            var pixels = eye.Scale;
            if (!eye.Parallel)
            {
                var toCenter = bounds.Center - eye.Position;
                var depth = MathF.Max(Vector3.Dot(toCenter, eye.Forward) - bounds.Radius, (toCenter.Length() - bounds.Radius) * eye.Reach);
                pixels /= MathF.Max(depth, eye.Near);
            }
            if (eye.Frustum.Intersects(bounds)) closest = MathF.Max(closest, pixels);
            // Out of view, only the distance counts: the camera may turn.
            else
            {
                if (!eye.Parallel) pixels = eye.Scale / MathF.Max((bounds.Center - eye.Position).Length() - bounds.Radius, eye.Near);
                turned = MathF.Max(turned, pixels);
            }
        }

        // Shader assets and graphs make their own texture coordinates.
        var known = item.Material.Root is not CustomMaterial;
        var mapping = item.Mapping(0);
        var density = 0f;
        var measured = true;
        var mode = (int)mapping.Triplanar.X;
        if (known && mode != (int)TextureProjection.Uv)
            density = mapping.Triplanar.Y / (mode == (int)TextureProjection.TriplanarObject ? Stretch(item, bounds) : 1);
        else if (known)
        {
            measured = Density(item.Mesh, out density);
            density /= Stretch(item, bounds);
        }

        if (slots is not null)
            foreach (var slot in slots)
                if (slot.Texture.Streaming is { Active: true } streamed && !Replaced(swapped, slot.Binding))
                    Tell(slot.Texture, streamed, slot.Binding == 1);
        Swapped(swapped.Albedo, false);
        Swapped(swapped.Normal, true);
        Swapped(swapped.MetallicRoughness, false);
        Swapped(swapped.Occlusion, false);
        Swapped(swapped.Emissive, false);
        Swapped(swapped.ClearCoatNormal, false);
        return measured;

        void Swapped(Texture? texture, bool normal)
        {
            if (texture?.Streaming is { Active: true } streamed) Tell(texture, streamed, normal);
        }

        void Tell(Texture texture, StreamedLevels streamed, bool normal)
        {
            if (!measured)
            {
                // Until its size is known it keeps the levels it has.
                streamed.Visible = Math.Min(streamed.Visible, streamed.Loaded);
                return;
            }
            var uv = mapping.Uv;
            if (normal)
            {
                var own = mapping.NormalUv;
                uv = new(own.X * uv.X + own.Y * uv.Z, own.X * uv.Y + own.Y * uv.W, own.Z * uv.X + own.W * uv.Z, own.Z * uv.Y + own.W * uv.W);
            }
            var texels = density * TextureBudget.LeastStretch(uv.X * texture.Width, uv.Y * texture.Width, uv.Z * texture.Height, uv.W * texture.Height);
            if (closest > 0) TextureStreamer.See(streamed, texels / closest, visible: true);
            if (turned > 0) TextureStreamer.See(streamed, texels / turned, visible: false);
        }
    }

    /// <summary>False when the time to measure in is up for this frame.</summary>
    private bool Density(Mesh mesh, out float density)
    {
        if (mesh.TexelDensity(measure: false, out density)) return true;
        if (_measuring >= MeasureMilliseconds) return false;
        var start = Stopwatch.GetTimestamp();
        mesh.TexelDensity(measure: true, out density);
        _measuring += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return true;
    }

    private static bool Streams(in MaterialMaps maps) => maps.Replaced != 0 && (Active(maps.Albedo) || Active(maps.Normal) || Active(maps.MetallicRoughness)
        || Active(maps.Occlusion) || Active(maps.Emissive) || Active(maps.ClearCoatNormal));

    private static bool Active(Texture? texture) => texture?.Streaming is { Active: true };

    private static bool Replaced(in MaterialMaps maps, uint binding) => maps.Replaced != 0 && maps.Replaces(binding switch
    {
        0 => MaterialProperties.Albedo,
        1 => MaterialProperties.NormalMap,
        2 => MaterialProperties.MetallicRoughnessMap,
        3 => MaterialProperties.OcclusionMap,
        4 => MaterialProperties.EmissiveMap,
        7 => MaterialProperties.ClearCoatNormalMap,
        _ => 0,
    });

    /// <summary>How much larger the item is than its mesh, along the axis it is stretched most.</summary>
    private static float Stretch(in RenderItem item, in BoundingSphere bounds)
    {
        var world = item.Transform;
        var axes = MathF.Max(new Vector3(world.M11, world.M12, world.M13).LengthSquared(),
            MathF.Max(new Vector3(world.M21, world.M22, world.M23).LengthSquared(), new Vector3(world.M31, world.M32, world.M33).LengthSquared()));
        var scale = MathF.Sqrt(axes);
        // The joints of a pose can carry the size instead of the transform.
        if (item.Skin is not null && item.Mesh.Bounds.Radius > 0) scale = MathF.Max(scale, bounds.Radius / item.Mesh.Bounds.Radius);
        return MathF.Max(scale, 1e-6f);
    }

    /// <summary>For the debug views: 0 when the albedo does not stream, or its finest level in memory plus one.</summary>
    private static uint LoadedLevel(in RenderItem item) =>
        item.Albedo.Streaming is { Active: true } streamed ? (uint)Math.Min(streamed.Loaded + 1, 255) << 24 : 0;
}
