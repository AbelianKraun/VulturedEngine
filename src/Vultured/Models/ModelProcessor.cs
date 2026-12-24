using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Applies <see cref="ModelImportSettings"/> to a model read from a file.</summary>
internal static class ModelProcessor
{
    /// <param name="findMaterial">The project material for a material name, for <see cref="ModelMaterials.UseExisting"/>.</param>
    public static ImportedModel Apply(ImportedModel model, ModelImportSettings settings, Func<string, string?>? findMaterial = null)
    {
        settings.Validate();
        var notes = new List<ModelNote>(model.Notes);
        model = model with { Settings = settings };
        model = Animations(model, settings, notes);
        model = Materials(model, settings, findMaterial, notes);
        LeftOut("camera", settings.ImportCameras, model.Cameras.Count);
        LeftOut("light", settings.ImportLights, model.Lights.Count);
        if (!settings.ImportCameras) model = model with { Cameras = [], Nodes = [.. model.Nodes.Select(node => node with { Camera = -1 })] };
        if (!settings.ImportLights) model = model with { Lights = [], Nodes = [.. model.Nodes.Select(node => node with { Light = -1 })] };
        if (settings.Factor != 1) model = Resize(model, settings.Factor);
        if (settings.Rotation != Quaternion.Identity) model = Turn(model, settings.Rotation);
        if (settings.Hierarchy == ModelHierarchyMode.Merge) model = Merge(model, notes);
        model = model with { Meshes = [.. model.Meshes.Select(mesh => Geometry(mesh, settings))] };
        return model with { Notes = notes };

        void LeftOut(string name, bool imported, int count)
        {
            if (!imported && count > 0) notes.Add(new(ModelNoteKind.Info, $"The file has {count} {name}{(count == 1 ? "" : "s")}, which the import settings leave out."));
        }
    }

    private static ImportedMesh Geometry(ImportedMesh mesh, ModelImportSettings settings)
    {
        if (settings.Normals == ModelVectors.Calculate) mesh = MeshProcessing.CalculateNormals(mesh, settings.SmoothingAngle);
        var tangents = settings.Normals == ModelVectors.Calculate || settings.Tangents == ModelVectors.Calculate;
        mesh = mesh with
        {
            Primitives = [.. mesh.Primitives.Select(primitive =>
            {
                if (tangents) primitive = MeshProcessing.CalculateTangents(primitive);
                if (settings.Weld) primitive = MeshProcessing.Weld(primitive);
                if (settings.GenerateLightmapUvs) primitive = MeshProcessing.GenerateLightmapUvs(primitive);
                return settings.OptimizeOrder ? MeshProcessing.OptimizeOrder(primitive) : primitive;
            })],
        };
        if (settings.LodLevels == 0) return mesh;
        // The levels of two parts switch at sizes of their own, so the line where the parts meet stays in every level.
        var (seen, shared) = (new HashSet<Vector3>(), new HashSet<Vector3>());
        foreach (var primitive in mesh.Primitives.Skip(mesh.Primitives.Count > 1 ? 0 : 1))
        {
            var own = primitive.Data.Vertices.Select(vertex => vertex.Position).ToHashSet();
            shared.UnionWith(own.Where(seen.Contains));
            seen.UnionWith(own);
        }
        foreach (var primitive in mesh.Primitives) primitive.Data.GenerateLods(settings.Lods, shared);
        return mesh;
    }

    private static ImportedModel Animations(ImportedModel model, ModelImportSettings settings, List<ModelNote> notes)
    {
        if (!settings.ImportAnimations) return model with { Animations = [] };
        if (settings.RootBone is { } root && model.Nodes.All(node => node.Name != root))
            notes.Add(new(ModelNoteKind.Warning, $"The model has no bone named '{root}' for its root motion."));
        if (settings.Clips is not { } wanted) return model;
        var clips = new List<AnimationClip>();
        foreach (var clip in wanted)
        {
            var name = clip.Source ?? clip.Name;
            if (model.Animations.FirstOrDefault(animation => animation.Name == name) is not { } source)
                notes.Add(new(ModelNoteKind.Warning, $"The file has no animation named '{name}' for the clip '{clip.Name}'."));
            else if (clip.Start >= source.Duration && source.Duration > 0)
                notes.Add(new(ModelNoteKind.Warning, $"The clip '{clip.Name}' starts at {clip.Start:0.###} s, after the animation '{name}' ends at {source.Duration:0.###} s."));
            else clips.Add(ClipRange.Cut(source, clip.Name, clip.Start, clip.End == 0 ? source.Duration : MathF.Min(clip.End, source.Duration), clip.Loop));
        }
        return model with { Animations = clips };
    }

    private static ImportedModel Materials(ImportedModel model, ModelImportSettings settings, Func<string, string?>? find, List<ModelNote> notes)
    {
        foreach (var name in settings.MaterialRemap?.Keys.Where(name => model.Materials.All(material => material.Name != name)) ?? [])
            notes.Add(new(ModelNoteKind.Warning, $"The model has no material named '{name}' to replace."));
        if (settings.Materials == ModelMaterials.None)
            return model with
            {
                Materials = [], Images = [], Variants = [],
                Meshes = [.. model.Meshes.Select(mesh => mesh with { Primitives = [.. mesh.Primitives.Select(primitive => primitive with { Material = -1, VariantMaterials = [] })] })],
            };
        if (settings.Materials == ModelMaterials.UseExisting)
            notes.AddRange(model.Materials.Where(material => settings.MaterialRemap?.ContainsKey(material.Name) != true && find?.Invoke(material.Name) is null)
                .Select(material => new ModelNote(ModelNoteKind.Info, $"The project has no material named '{material.Name}', so the file's own is used.")));
        return model with
        {
            Materials = [.. model.Materials.Select(material => material with
            {
                Asset = settings.MaterialRemap?.GetValueOrDefault(material.Name)
                    ?? (settings.Materials == ModelMaterials.UseExisting ? find?.Invoke(material.Name) : null),
            })],
        };
    }

    private static ImportedModel Resize(ImportedModel model, float factor) => model with
    {
        Nodes = [.. model.Nodes.Select(node => node with { Translation = node.Translation * factor })],
        Meshes = [.. model.Meshes.Select(mesh => mesh with { Primitives = [.. mesh.Primitives.Select(primitive => Move(primitive, Matrix4x4.CreateScale(factor)))] })],
        Skins = [.. model.Skins.Select(skin => skin with
        {
            InverseBindMatrices = [.. skin.InverseBindMatrices.Select(matrix => { matrix.Translation *= factor; return matrix; })],
        })],
        Animations = [.. model.Animations.Select(clip => new AnimationClip(clip.Name,
            [.. clip.Channels.Select(channel => channel is VectorChannel { Path: AnimationPath.Translation } move
                ? move with { Values = [.. move.Values.Select(value => value * factor)] } : channel)]) { Loop = clip.Loop, Events = clip.Events })],
        Materials = [.. model.Materials.Select(material => material with
        {
            Layers = material.Layers with
            {
                Thickness = material.Layers.Thickness * factor,
                AttenuationDistance = material.Layers.AttenuationDistance == float.MaxValue ? float.MaxValue : material.Layers.AttenuationDistance * factor,
            },
        })],
        Cameras = [.. model.Cameras.Select(camera => camera with { Near = camera.Near * factor, Far = camera.Far * factor, OrthographicSize = camera.OrthographicSize * factor })],
        Lights = [.. model.Lights.Select(light => light with { Range = light.Range * factor })],
    };

    /// <summary>Turns the root nodes, so every path, skin and key below them stays the same.</summary>
    private static ImportedModel Turn(ImportedModel model, Quaternion rotation) => model with
    {
        Nodes = [.. model.Nodes.Select((node, index) => !model.Roots.Contains(index) ? node : node with
        {
            Translation = Vector3.Transform(node.Translation, rotation), Rotation = rotation * node.Rotation,
        })],
        Animations = [.. model.Animations.Select(clip => new AnimationClip(clip.Name,
            [.. clip.Channels.Select(channel => !model.Roots.Contains(channel.TargetNode) ? channel : channel switch
            {
                VectorChannel { Path: AnimationPath.Translation } move => move with { Values = [.. move.Values.Select(value => Vector3.Transform(value, rotation))] },
                RotationChannel turn => turn with { Values = [.. turn.Values.Select(value => rotation * value)] },
                _ => channel,
            })]) { Loop = clip.Loop, Events = clip.Events })],
    };

    private static ImportedModel Merge(ImportedModel model, List<ModelNote> notes)
    {
        var reason = model.Skins.Count > 0 ? "has a skeleton" : model.Animations.Count > 0 ? "is animated"
            : model.Meshes.Any(mesh => mesh.Primitives.Any(primitive => primitive.MorphTargets.Count > 0)) ? "has morph targets" : null;
        if (reason is not null)
        {
            notes.Add(new(ModelNoteKind.Warning, $"The nodes were not merged, because the model {reason}."));
            return Kept();
        }
        var parts = new Dictionary<string, (ImportedPrimitive First, MeshData Data)>(StringComparer.Ordinal);
        var nodes = new List<ImportedNode> { new(model.Name, Vector3.Zero, Quaternion.Identity, Vector3.One, -1, [], 0, -1) };
        foreach (var root in model.Roots) Visit(root, Matrix4x4.Identity);
        if (parts.Count == 0) return Kept();
        return model with
        {
            Nodes = nodes,
            Roots = [.. Enumerable.Range(0, nodes.Count)],
            Meshes = [new ImportedMesh(model.Name, [.. parts.Values.Select(part => part.First with { Data = part.Data })])],
        };

        // The settings of a model say how it was made, and the paths of its parts follow them.
        ImportedModel Kept() => model with { Settings = model.Settings! with { Hierarchy = ModelHierarchyMode.Keep } };

        void Visit(int index, Matrix4x4 parent)
        {
            var node = model.Nodes[index];
            var world = Matrix4x4.CreateScale(node.Scale) * Matrix4x4.CreateFromQuaternion(node.Rotation) * Matrix4x4.CreateTranslation(node.Translation) * parent;
            if (node.Mesh >= 0)
                foreach (var primitive in model.Meshes[node.Mesh].Primitives)
                {
                    var key = $"{primitive.Material}/{string.Join(',', primitive.VariantMaterials)}";
                    if (!parts.TryGetValue(key, out var part)) parts.Add(key, part = (primitive, new()));
                    var moved = Move(primitive, world).Data;
                    var first = (uint)part.Data.Vertices.Count;
                    part.Data.Vertices.AddRange(moved.Vertices);
                    foreach (var corner in moved.Indices) part.Data.Indices.Add(first + corner);
                }
            if ((node.Camera >= 0 || node.Light >= 0) && Matrix4x4.Decompose(world, out _, out var rotation, out var position))
                nodes.Add(node with { Translation = position, Rotation = rotation, Scale = Vector3.One, Parent = -1, Children = [], Mesh = -1 });
            foreach (var child in node.Children) Visit(child, world);
        }
    }

    private static ImportedPrimitive Move(ImportedPrimitive primitive, Matrix4x4 matrix)
    {
        var normals = NormalMatrix.Compute(matrix);
        var mirrored = matrix.GetDeterminant() < 0;
        var data = new MeshData { LightmapUvs = primitive.Data.LightmapUvs };
        data.Vertices.EnsureCapacity(primitive.Data.Vertices.Count);
        foreach (var vertex in primitive.Data.Vertices)
            data.Vertices.Add(vertex with
            {
                Position = Vector3.Transform(vertex.Position, matrix),
                Normal = Unit(Vector3.TransformNormal(vertex.Normal, normals)),
                Tangent = new(Unit(Vector3.TransformNormal(vertex.Tangent.AsVector3(), matrix)), mirrored ? -vertex.Tangent.W : vertex.Tangent.W),
            });
        data.Indices.AddRange(primitive.Data.Indices);
        if (mirrored)
        {
            var indices = CollectionsMarshal.AsSpan(data.Indices);
            for (var i = 0; i + 2 < indices.Length; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        }
        data.SkinWeights.AddRange(primitive.Data.SkinWeights);
        return primitive with
        {
            Data = data,
            MorphTargets = [.. primitive.MorphTargets.Select(target => target with { Positions = [.. target.Positions.Select(delta => Vector3.TransformNormal(delta, matrix))] })],
        };

        static Vector3 Unit(Vector3 value) => value.LengthSquared() > 1e-20f ? Vector3.Normalize(value) : value;
    }
}
