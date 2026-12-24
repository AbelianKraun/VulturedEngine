using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

// Marks in soft ground (Renderer.GroundMarks.cs on desktop): the same map of tiles, in a repeating texture that mesh.wgsl
// looks into along the view. The browser draws no tessellated ground, so neither the terrain nor a mesh is raised.
internal sealed partial class WebGpuRenderer
{
    private static readonly Half[] GroundChain = new Half[GroundMarkTile.ChainSamples * 2];

    /// <summary>Uploads the marks around the camera that are new to the picture.</summary>
    /// <returns>ground_marks and ground_camera of the shader's Frame; zero without marks.</returns>
    private static (Vector4 Marks, Vector4 Camera) PrepareGroundMarks(SceneGroundMarks marks, Vector3 camera)
    {
        if (!marks.HasMarks && !_groundDrawn || marks.Follow(camera) is not { } map)
        {
            _groundDrawn = false;
            return default;
        }
        _groundDrawn = true;
        if (map != _groundMap)
        {
            // A map from before was written into another texture.
            map.Reset();
            marks.Follow(camera);
            GroundTexture(map.Size, GroundMarkTile.Levels);
            _groundMap = map;
        }
        for (var index = 0; index < map.Pending.Count; index++)
        {
            var slot = map.Pending[index].Slot;
            marks.Write(map, index, GroundChain);
            GroundTile(slot % map.Tiles, slot / map.Tiles, GroundMarkTile.Size, MemoryMarshal.AsBytes<Half>(GroundChain).ToArray());
        }
        var uniforms = marks.Uniforms(camera, followed: false);
        return (uniforms.Marks, new(camera.X, camera.Z, 0, 0));
    }

    private static GroundMarkMap? _groundMap;
    private static bool _groundDrawn;

    [JSImport("groundTexture", "vulturedWeb")]
    private static partial void GroundTexture(int size, int levels);
    [JSImport("groundTile", "vulturedWeb")]
    private static partial void GroundTile(int column, int row, int size, byte[] chain);
}
