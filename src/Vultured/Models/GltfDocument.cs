using System.Text.Json;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace Vultured;

public static partial class GltfImporter
{
    /// <summary>A 1x1 white PNG, which stands for an image that is not there.</summary>
    private static readonly byte[] BlankImage = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==");

    /// <summary>What SharpGLTF drops from a file: its material variants, and which extensions it needs.</summary>
    private sealed class GltfDocument
    {
        private const string VariantsExtension = "KHR_materials_variants";

        /// <summary>Extensions a file can require, because the importer or SharpGLTF reads them or a file without them looks nearly the same.</summary>
        private static readonly HashSet<string> Known =
        [
            VariantsExtension, "KHR_materials_clearcoat", "KHR_materials_sheen", "KHR_materials_anisotropy", "KHR_materials_transmission",
            "KHR_materials_volume", "KHR_materials_iridescence", "KHR_materials_ior", "KHR_materials_specular", "KHR_materials_emissive_strength",
            "KHR_materials_unlit", "KHR_materials_diffuse_transmission", "KHR_materials_dispersion", "KHR_texture_transform",
            "KHR_lights_punctual", "KHR_mesh_quantization",
        ];

        private readonly Dictionary<(int Mesh, int Primitive), int[]> _materials = [];

        public string[] Variants { get; private set; } = [];
        public List<ModelNote> Notes { get; } = [];

        /// <summary>Reads the variants and returns the document SharpGLTF is to parse.</summary>
        public string Read(string json)
        {
            var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("The glTF file is not a JSON object.");
            var required = (root["extensionsRequired"] as JsonArray ?? []).Select(name => (string)name!).ToArray();
            if (required.Where(name => !Known.Contains(name)).ToArray() is { Length: > 0 } unknown)
                throw new NotSupportedException($"The file requires {string.Join(", ", unknown)}, which Vultured does not read. Export it without {(unknown.Length == 1 ? "it" : "them")}.");
            ReadVariants(root);
            var changed = UseFallbackImages(root);
            if (!required.Contains(VariantsExtension)) return changed ? root.ToJsonString() : json;
            var rest = new JsonArray([.. required.Where(name => name != VariantsExtension).Select(name => JsonValue.Create(name))]);
            if (rest.Count == 0) root.Remove("extensionsRequired");
            else root["extensionsRequired"] = rest;
            return root.ToJsonString();
        }

        /// <summary>
        /// Draws each texture that also comes as WebP, Basis or DDS with its PNG or JPEG image. SharpGLTF would pick the other,
        /// which has no decoder here. The images nothing uses any more become a white pixel, so that no index changes.
        /// </summary>
        private static bool UseFallbackImages(JsonObject root)
        {
            var textures = (root["textures"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
            var dropped = new HashSet<int>();
            var changed = false;
            foreach (var texture in textures)
                foreach (var name in (string[])["KHR_texture_basisu", "EXT_texture_webp", "MSFT_texture_dds"])
                    if (texture["extensions"] is JsonObject extensions && extensions[name]?["source"] is { } source)
                    {
                        dropped.Add((int)source);
                        changed = extensions.Remove(name);
                    }
            foreach (var texture in textures)
                if ((int?)texture["source"] is { } used) dropped.Remove(used);
            if (root["images"] is JsonArray images)
                foreach (var index in dropped)
                    if ((uint)index < (uint)images.Count)
                        images[index] = new JsonObject { ["name"] = (string?)images[index]?["name"], ["uri"] = "data:image/png;base64," + Convert.ToBase64String(BlankImage) };
            return changed;
        }

        private void ReadVariants(JsonObject root)
        {
            if (root["extensions"]?[VariantsExtension]?["variants"] is not JsonArray variants) return;
            Variants = [.. variants.Select((variant, index) => (string?)variant?["name"] ?? $"Variant {index}")];
            var meshes = root["meshes"] as JsonArray ?? [];
            for (var mesh = 0; mesh < meshes.Count; mesh++)
            {
                var primitives = meshes[mesh]?["primitives"] as JsonArray ?? [];
                for (var primitive = 0; primitive < primitives.Count; primitive++)
                {
                    if (primitives[primitive]?["extensions"]?[VariantsExtension]?["mappings"] is not JsonArray mappings) continue;
                    var materials = new int[Variants.Length];
                    Array.Fill(materials, -1);
                    foreach (var mapping in mappings)
                        foreach (var variant in mapping?["variants"] as JsonArray ?? [])
                            if ((int?)variant is { } index && (uint)index < (uint)materials.Length) materials[index] = (int?)mapping!["material"] ?? -1;
                    _materials[(mesh, primitive)] = materials;
                }
            }
        }

        public int[] VariantMaterials(int mesh, int primitive) => _materials.GetValueOrDefault((mesh, primitive), []);

        /// <summary>Notes an extension whose data does not reach the model.</summary>
        public void Report(string extension)
        {
            var lost = extension switch
            {
                "KHR_materials_pbrSpecularGlossiness" => "its materials keep only the metallic and roughness values that the file also has",
                "EXT_mesh_gpu_instancing" => "each instanced mesh is drawn once",
                "KHR_texture_basisu" or "EXT_texture_webp" or "MSFT_texture_dds" => "only the PNG or JPEG images of its textures can be read",
                "KHR_animation_pointer" => "animations move nodes and morph targets only",
                "KHR_node_visibility" => "every node is visible",
                "KHR_materials_volume_scatter" or "KHR_materials_diffuse_roughness" => "its materials are drawn without it",
                _ => null,
            };
            if (lost is not null) Warn(Notes, $"The file uses {extension}, which is not imported: {lost}.");
            else if (!Known.Contains(extension) && !extension.StartsWith("KHR_xmp", StringComparison.Ordinal))
                Info(Notes, $"The file uses {extension}, which is not imported.");
        }
    }
}
