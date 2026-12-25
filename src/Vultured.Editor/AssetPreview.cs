using System.Numerics;
using ImGuiNET;
using StbImageSharp;
using Vultured.Logic;

namespace Vultured.Editor;

internal sealed record AssetPreview(string Details, int Width = 0, int Height = 0, uint[]? Pixels = null,
    (Vector2 From, Vector2 To)[]? Lines = null)
{
    public static AssetPreview Read(ProjectAssets assets, PrefabAssets prefabs, string key)
    {
        if (ProjectAssets.IsVideo(key) || ProjectAssets.IsShader(key) || ProjectAssets.IsCompressedAudio(key))
            return new($"{Path.GetExtension(key)[1..].ToUpperInvariant()} · {new FileInfo(assets.TextureFile(key)).Length:N0} bytes");
        if (ProjectAssets.IsPreset(key))
        {
            var preset = ComponentPresets.Read(assets, key);
            return new($"{preset.Type.Label} preset{(preset.Default ? $" · default for a new {preset.Type.Label}" : "")}");
        }
        if (ProjectAssets.IsMaterial(key)) return Material(assets.ReadMaterial(key), ReadAlbedo);
        if (ProjectAssets.IsInputMap(key))
        {
            var map = assets.ReadInputMap(key);
            return new($"Input actions · {map.Sets.Sum(set => set.Actions.Length)} actions in {map.Sets.Length} sets");
        }
        if (ProjectAssets.IsStringTable(key))
        {
            var table = assets.ReadStringTable(key);
            return new($"String table · {table.Keys.Count()} keys in {string.Join(", ", table.Languages)}");
        }
        if (ProjectAssets.IsFont(key)) return new(FormattableString.Invariant($"Font · {new FileInfo(assets.TextureFile(key)).Length:N0} bytes"));
        if (ProjectAssets.IsSurfaceType(key)) return new("Surface type");
        if (ProjectAssets.IsWeatherProfile(key)) return new("Weather profile");
        if (ProjectAssets.IsAnimatorController(key))
        {
            var controller = assets.ReadAnimatorController(key);
            return new($"Animator controller · {controller.Machines.Sum(item => AnimatorGraph.Of(item.Machine).States.Length)} states, {controller.Parameters.Length} parameters, {controller.Layers.Length + 1} layers");
        }
        if (ProjectAssets.IsGraph(key))
            return new(assets.ReadGraph(key) switch
            {
                BehaviourTreeGraph tree => $"Behaviour tree · {tree.Nodes.Length} nodes, {tree.Blackboard.Length} values",
                StateMachineGraph machine => $"State machine · {LogicGraphEditing.Paths(machine.Machine).Count()} states, {machine.Blackboard.Length} values",
                _ => "",
            });
        if (ProjectAssets.IsSpriteRig(key))
        {
            var rig = assets.ReadSpriteRig(key);
            return new($"Sprite rig · {rig.Bones.Length} bones, {rig.Parts.Length} parts, {rig.Clips.Length} clips");
        }
        if (ProjectAssets.IsDialogue(key)) return new($"Dialogue · {assets.ReadDialogue(key, out _).Nodes.Count} nodes");
        if (ProjectAssets.IsSubtitleTrack(key)) return new($"Subtitles · {assets.ReadSubtitles(key).Cues.Count} cues");
        if (ProjectAssets.IsFracture(key))
        {
            var fracture = assets.ReadFracture(key);
            return new($"Fracture · {fracture.Pieces.Count} pieces{(fracture.Chunks > 1 ? $" in {fracture.Chunks} chunks" : "")}{(fracture.Source is { } mesh ? $" of {mesh}" : "")}");
        }
        if (ProjectAssets.IsRagdoll(key)) return new($"Ragdoll · {assets.ReadRagdoll(key).Bones.Length} bodies");
        if (ProjectAssets.IsAvatar(key)) return new($"Avatar · {assets.ReadAvatar(key).Bones.Length} bones");
        if (ProjectAssets.IsLightProfile(key) || LightProfile.IsBuiltIn(key)) return LightProfileEditing.Preview(assets.ReadLightProfile(key));
        if (ProjectAssets.IsTileset(key)) return new($"Tileset · {assets.ReadTileset(key).Tiles.Length} tiles");
        if (ProjectAssets.IsImage(key) || ProjectAssets.IsSkybox(key))
        {
            if (ProjectAssets.IsSkybox(key))
            {
                var image = assets.ReadHdr(key);
                return Sample(image.Width, image.Height, index =>
                {
                    var color = new Vector3(image.Rgba[index], image.Rgba[index + 1], image.Rgba[index + 2]);
                    return Pack(new(ToSrgb(color / (Vector3.One + color)), 1));
                });
            }
            using var stream = ((TextureAsset)assets.LoadImported(key)).Open();
            var data = CookedTexture.ReadData(stream);
            int mip = 0;
            while (mip + 1 < data.Levels.Length && CookedTexture.Dimension(Math.Max(data.Width, data.Height), mip) > 96)
                mip++;
            var preview = Raster(CookedTexture.Dimension(data.Width, mip), CookedTexture.Dimension(data.Height, mip), data.DecodeLevel(mip));
            return preview with { Details = $"{data.Width} × {data.Height} · {data.Format} · {data.Levels.Length} mips" };
        }
        if (ProjectAssets.IsModel(key))
            return Geometry(assets, ModelHierarchy.CreateHierarchy(assets.Read(key), key), Path.GetExtension(key)[1..].ToUpperInvariant());
        if (ProjectAssets.IsPrefab(key))
        {
            var scene = new Scene();
            var node = prefabs.Instantiate(scene, key);
            return Geometry(assets, node, "Prefab");
        }
        if (key.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            var pcm = assets.ReadAudio(key);
            var lines = new (Vector2, Vector2)[64];
            for (var index = 0; index < lines.Length; index++)
            {
                var from = index * (long)pcm.Samples.Length / lines.Length;
                var to = (index + 1) * (long)pcm.Samples.Length / lines.Length;
                var peak = 0;
                for (var sample = from; sample < to; sample++)
                    peak = Math.Max(peak, Math.Abs((int)pcm.Samples[sample]));
                var x = (index + 0.5f) / lines.Length;
                var height = peak / 65536f;
                lines[index] = (new(x, 0.5f - height), new(x, 0.5f + height));
            }
            return new(FormattableString.Invariant($"{pcm.Samples.Length / (double)(pcm.SampleRate * pcm.Channels):0.00} s, {pcm.SampleRate} Hz, {pcm.Channels} ch"), Lines: lines);
        }
        var values = assets.ReadHeightmap(key, out var size);
        return Sample(size, size, index => Pack(new(new Vector3(values[index / 4]), 1)));

        ImageResult ReadAlbedo(string path)
        {
            using var stream = assets.OpenPixels(path);
            return CookedTexture.ReadImage(stream);
        }
    }

    /// <summary>The colour of a terrain layer with its tint.</summary>
    public static AssetPreview Layer(TerrainLayer layer)
    {
        var pixels = TerrainLayerImages.Resize(layer.Rgba, layer.Size, Math.Min(layer.Size, 48), srgb: true);
        var size = Math.Min(layer.Size, 48);
        return Sample(size, size, index => Pack(new(ToSrgb(layer.Tint * new Vector3(MathF.Pow(pixels[index] / 255f, 2.2f),
            MathF.Pow(pixels[index + 1] / 255f, 2.2f), MathF.Pow(pixels[index + 2] / 255f, 2.2f))), 1)));
    }

    private static AssetPreview Raster(int width, int height, byte[] rgba) =>
        Sample(width, height, index =>
            (uint)(rgba[index] | rgba[index + 1] << 8 | rgba[index + 2] << 16 | rgba[index + 3] << 24));

    private static AssetPreview Sample(int width, int height, Func<int, uint> read)
    {
        var scale = Math.Min(1f, 48f / Math.Max(width, height));
        var columns = Math.Max(1, (int)MathF.Round(width * scale));
        var rows = Math.Max(1, (int)MathF.Round(height * scale));
        var pixels = new uint[columns * rows];
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < columns; x++)
                pixels[y * columns + x] = read((y * height / rows * width + x * width / columns) * 4);
        return new($"{width} × {height}", columns, rows, pixels);
    }

    private static AssetPreview Material(SurfaceSettings settings, Func<string, ImageResult> albedo)
    {
        const int size = 40;
        var pixels = new uint[size * size];
        var light = Vector3.Normalize(new Vector3(-0.45f, 0.55f, 0.85f));
        var half = Vector3.Normalize(light + Vector3.UnitZ);
        var tint = new Vector3(settings.BaseColor.X, settings.BaseColor.Y, settings.BaseColor.Z);
        var image = settings.Albedo is { } key ? albedo(key) : null;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var p = new Vector2((x + 0.5f) / size * 2 - 1, 1 - (y + 0.5f) / size * 2) * 1.08f;
                var coverage = Math.Clamp((1 - p.Length()) * (size / 2.16f) + .5f, 0, 1);
                if (coverage == 0) continue;
                var normal = new Vector3(p, MathF.Sqrt(MathF.Max(0, 1 - p.LengthSquared())));
                var diffuse = MathF.Max(0, Vector3.Dot(normal, light));
                var highlight = MathF.Pow(MathF.Max(0, Vector3.Dot(normal, half)), 6 + 100 * (1 - settings.Roughness));
                var color = tint;
                var alpha = settings.BaseColor.W;
                if (image is not null)
                {
                    var u = MathF.Atan2(normal.X, normal.Z) / MathF.Tau + 0.5f;
                    var v = MathF.Acos(normal.Y) / MathF.PI;
                    var index = (Math.Min(image.Height - 1, (int)(v * image.Height)) * image.Width + (int)(u * image.Width)) * 4;
                    color *= new Vector3(MathF.Pow(image.Data[index] / 255f, 2.2f),
                        MathF.Pow(image.Data[index + 1] / 255f, 2.2f), MathF.Pow(image.Data[index + 2] / 255f, 2.2f));
                    alpha *= image.Data[index + 3] / 255f;
                }
                color = color * (0.18f + diffuse * (0.85f - 0.62f * settings.Metallic))
                    + Vector3.Lerp(new Vector3(0.16f), color, settings.Metallic) * highlight + settings.EmissiveColor;
                pixels[y * size + x] = Pack(new(ToSrgb(color), alpha * coverage));
            }
        return new(FormattableString.Invariant($"{settings.ShadingModel} · metal {settings.Metallic:0.00} · roughness {settings.Roughness:0.00}"), size, size, pixels);
    }

    private static AssetPreview Geometry(ProjectAssets assets, Node root, string kind)
    {
        var nodes = SceneEditing.Traverse(root).ToArray();
        var geometry = new SceneRays(assets);
        var segments = new List<(Vector2, Vector2)>();
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        var parts = nodes.Count(node => geometry.MeshFor(node) is not null);
        foreach (var node in nodes)
        {
            if (geometry.MeshFor(node) is not { } mesh) continue;
            var world = node.WorldMatrix;
            // The parts share the 400 triangles, so the last ones of a large model are drawn too.
            var step = Math.Max(1, mesh.Indices.Count / 3 / Math.Clamp(400 / parts, 4, 96));
            for (var index = 0; index + 2 < mesh.Indices.Count && segments.Count < 1200; index += 3 * step)
            {
                var a = Project(mesh.Vertices[(int)mesh.Indices[index]].Position);
                var b = Project(mesh.Vertices[(int)mesh.Indices[index + 1]].Position);
                var c = Project(mesh.Vertices[(int)mesh.Indices[index + 2]].Position);
                segments.Add((a, b));
                segments.Add((b, c));
                segments.Add((c, a));
            }
            Vector2 Project(Vector3 point)
            {
                var p = Vector3.Transform(point, world);
                var xy = new Vector2(p.X - p.Z * 0.65f, -p.Y + (p.X * 0.55f + p.Z) * 0.42f);
                min = Vector2.Min(min, xy);
                max = Vector2.Max(max, xy);
                return xy;
            }
        }
        var extent = max - min;
        var scale = 0.85f / MathF.Max(0.0001f, MathF.Max(extent.X, extent.Y));
        var center = (max + min) * 0.5f;
        // Without a mesh, such as in a prefab of a light, the tile shows the icon.
        return new($"{kind} · {nodes.Length} nodes", Lines: segments.Count == 0 ? null : segments.Select(edge =>
            ((edge.Item1 - center) * scale + new Vector2(0.5f), (edge.Item2 - center) * scale + new Vector2(0.5f))).ToArray());
    }

    private static Vector3 ToSrgb(Vector3 color) =>
        new(MathF.Pow(MathF.Max(0, color.X), 1 / 2.2f), MathF.Pow(MathF.Max(0, color.Y), 1 / 2.2f),
            MathF.Pow(MathF.Max(0, color.Z), 1 / 2.2f));

    private static uint Pack(Vector4 c)
    {
        var rgba = Vector4.Clamp(c, Vector4.Zero, Vector4.One) * 255 + new Vector4(0.5f);
        return (uint)rgba.X | (uint)rgba.Y << 8 | (uint)rgba.Z << 16 | (uint)rgba.W << 24;
    }

    public void Draw(float size)
    {
        var origin = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(size));
        if (ImGui.IsItemVisible()) DrawAt(origin, size);
    }

    internal void DrawAt(Vector2 origin, float size) => DrawAt(ImGui.GetWindowDrawList(), origin, size);

    internal void DrawAt(ImDrawListPtr draw, Vector2 origin, float size)
    {
        draw.AddRectFilled(origin, origin + new Vector2(size), ImGui.GetColorU32(ImGuiCol.FrameBg), 4 * EditorStyle.Scale);
        if (Pixels is { } pixels)
        {
            var step = size / Math.Max(Width, Height);
            var start = origin + (new Vector2(size) - new Vector2(Width, Height) * step) * 0.5f;
            if (step > 1 && Width > 1 && Height > 1) DrawGrid(draw, pixels, start, step);
            else DrawCells(draw, pixels, start, step);
        }
        if (Lines is { } lines)
            foreach (var (from, to) in lines)
                draw.AddLine(origin + from * size, origin + to * size, 0xbff5cb57);
    }

    private void DrawCells(ImDrawListPtr draw, uint[] pixels, Vector2 start, float step)
    {
        var stride = Math.Max(1, (int)MathF.Ceiling(1f / step));
        for (var y = 0; y < Height; y += stride)
            for (var x = 0; x < Width; x += stride)
            {
                var w = Math.Min(stride, Width - x);
                var h = Math.Min(stride, Height - y);
                var value = pixels[(y + h / 2) * Width + x + w / 2];
                if (value >> 24 == 0) continue;
                var point = start + new Vector2(x, y) * step;
                draw.AddRectFilled(point, point + new Vector2(w, h) * step, value);
            }
    }

    // PrimReserve can start a new 16-bit index range, so read the base vertex after reserving.
    private unsafe void DrawGrid(ImDrawListPtr draw, uint[] pixels, Vector2 start, float step)
    {
        var cell = new Vector2(Width, Height) * step / new Vector2(Width - 1, Height - 1);
        var white = ImGui.GetFontTexUvWhitePixel();
        var vertexCount = Width * Height;
        var indexCount = (Width - 1) * (Height - 1) * 6;
        draw.PrimReserve(indexCount, vertexCount);
        var list = draw.NativePtr;
        var vertices = new Span<ImDrawVert>(list->_VtxWritePtr, vertexCount);
        var indices = new Span<ushort>(list->_IdxWritePtr, indexCount);
        var next = 0;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var i = y * Width + x;
            vertices[i] = new() { pos = start + new Vector2(x, y) * cell, uv = white, col = pixels[i] };
            if (x == Width - 1 || y == Height - 1) continue;
            var top = (int)list->_VtxCurrentIdx + i;
            var bottom = top + Width;
            indices[next++] = (ushort)top;
            indices[next++] = (ushort)(top + 1);
            indices[next++] = (ushort)(bottom + 1);
            indices[next++] = (ushort)top;
            indices[next++] = (ushort)(bottom + 1);
            indices[next++] = (ushort)bottom;
        }
        list->_VtxWritePtr += vertexCount;
        list->_IdxWritePtr += indexCount;
        list->_VtxCurrentIdx += (uint)vertexCount;
    }
}
