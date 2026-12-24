using System.Text.Json;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace Vultured;

public static partial class GltfImporter
{
    /// <summary>A 1x1 white PNG, which stands for an image that is not there.</summary>
    internal static readonly byte[] BlankImage = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==");

    /// <summary>What SharpGLTF drops from a file: its material variants, its compressed data, and which extensions it needs.</summary>
    /// <param name="binaryChunk">The buffer inside a .glb file.</param>
    /// <param name="readFile">Reads another file by the URI in the document.</param>
    private sealed class GltfDocument(ReadOnlyMemory<byte> binaryChunk, Func<string, byte[]> readFile)
    {
        private const string VariantsExtension = "KHR_materials_variants";

        /// <summary>Extensions a file can require, because the importer or SharpGLTF reads them or a file without them looks nearly the same.</summary>
        private static readonly HashSet<string> Known =
        [
            VariantsExtension, "KHR_materials_clearcoat", "KHR_materials_sheen", "KHR_materials_anisotropy", "KHR_materials_transmission",
            "KHR_materials_volume", "KHR_materials_iridescence", "KHR_materials_ior", "KHR_materials_specular", "KHR_materials_emissive_strength",
            "KHR_materials_unlit", "KHR_materials_diffuse_transmission", "KHR_materials_dispersion", "KHR_texture_transform",
            "KHR_lights_punctual", GltfDecompressor.Quantization, GltfDecompressor.Draco, .. GltfDecompressor.Meshopt, .. GltfDecompressor.Images,
        ];

        private readonly Dictionary<(int Mesh, int Primitive), int[]> _materials = [];

        public string[] Variants { get; private set; } = [];
        public List<ModelNote> Notes { get; } = [];
        public IReadOnlyList<string> Compression { get; private set; } = [];
        /// <summary>The geometry that was compressed.</summary>
        public byte[] Decoded { get; private set; } = [];
        private Dictionary<int, byte[]> _images = [];

        /// <summary>The file of an image that SharpGLTF does not know, or null.</summary>
        public byte[]? OwnImage(int index) => _images.GetValueOrDefault(index);

        /// <summary>Reads the variants and the compressed data, and returns the document SharpGLTF is to parse.</summary>
        public string Read(string json)
        {
            var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("The glTF file is not a JSON object.");
            var required = (root["extensionsRequired"] as JsonArray ?? []).Select(name => (string)name!).ToArray();
            if (required.Where(name => !Known.Contains(name)).ToArray() is { Length: > 0 } unknown)
                throw new NotSupportedException($"The file requires {string.Join(", ", unknown)}, which Vultured does not read. Export it without {(unknown.Length == 1 ? "it" : "them")}.");
            ReadVariants(root);
            var compressed = new GltfDecompressor(root, binaryChunk, readFile);
            compressed.Run();
            (Compression, Decoded, _images) = ([.. compressed.Compression], compressed.Decoded, compressed.OwnImages);
            CheckImages(root);
            if (root["extensionsRequired"] is JsonArray rest)
            {
                rest.RemoveAll(name => (string?)name == VariantsExtension);
                if (rest.Count == 0) root.Remove("extensionsRequired");
            }
            return root.ToJsonString();
        }

        /// <summary>Notes the textures that are left without an image, because it is in a format that is not read.</summary>
        private void CheckImages(JsonObject root)
        {
            foreach (var (texture, index) in (root["textures"] as JsonArray ?? []).Select((texture, index) => (texture, index)))
                if (texture is JsonObject && texture["source"] is null && (texture["extensions"] as JsonObject)?.FirstOrDefault(extension => extension.Value?["source"] is not null).Key is { } format)
                    Warn(Notes, $"The texture '{(string?)texture["name"] ?? $"Texture {index}"}' has only an image in {format}, which is not read. Materials draw without it.");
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
                "MSFT_texture_dds" or "EXT_texture_avif" => "only the PNG, JPEG, WebP and KTX2 images of its textures can be read",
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
