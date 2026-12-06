using System.Numerics;
using Vultured;

/// <summary>Meshes and textures every scene may use. Loaded once with the Sandbox and kept across scene switches.</summary>
internal sealed class SharedAssets : IDisposable
{
    public Mesh Cube { get; }
    public Mesh Sphere { get; }

    /// <summary>20 m square at y = 0, its checker repeated 20 times.</summary>
    public Mesh Ground { get; }

    public Texture White { get; }
    public Texture Checker { get; }

    /// <summary>Normal map of a 4x4 grid of round bumps.</summary>
    public Texture Bumps { get; }

    public SharedAssets(GraphicsDevice device)
    {
        Cube = Mesh.Create(device, MeshData.Cube());
        Sphere = Mesh.Create(device, MeshData.Sphere());
        Ground = Mesh.Create(device, MeshData.Plane(size: 20, uvRepeat: 20));
        White = Texture.SolidColor(device, Vector4.One);
        Checker = Texture.FromFile(device, Path.Combine(AppContext.BaseDirectory, "Assets", "checker.png"));
        Bumps = CreateBumpNormalMap(device);
    }

    /// <summary>Fully saturated colour for a hue from 0 to 1.</summary>
    public static Vector3 HueToRgb(float hue)
    {
        static float Channel(float h, float offset) => Math.Clamp(MathF.Abs((h * 6f + offset) % 6f - 3f) - 1f, 0f, 1f);
        return new Vector3(Channel(hue, 0f), Channel(hue, 4f), Channel(hue, 2f));
    }

    private static Texture CreateBumpNormalMap(GraphicsDevice device)
    {
        const int size = 256;
        static float Height(float u, float v)
        {
            var x = u * 4 % 1 - 0.5f;
            var y = v * 4 % 1 - 0.5f;
            return MathF.Max(0, 0.16f - (x * x + y * y)) * 0.6f;
        }

        var pixels = new byte[size * size * 4];
        for (var py = 0; py < size; py++)
        for (var px = 0; px < size; px++)
        {
            float u = (px + 0.5f) / size, v = (py + 0.5f) / size, step = 1f / size;
            var slopeU = (Height(u + step, v) - Height(u - step, v)) / (2 * step);
            var slopeV = (Height(u, v + step) - Height(u, v - step)) / (2 * step);
            // Green points up the image, towards decreasing V.
            var normal = Vector3.Normalize(new Vector3(-slopeU, slopeV, 1));
            var i = (py * size + px) * 4;
            pixels[i] = (byte)((normal.X * 0.5f + 0.5f) * 255);
            pixels[i + 1] = (byte)((normal.Y * 0.5f + 0.5f) * 255);
            pixels[i + 2] = (byte)((normal.Z * 0.5f + 0.5f) * 255);
            pixels[i + 3] = 255;
        }
        return new Texture(device, size, size, pixels, srgb: false);
    }

    public void Dispose()
    {
        Cube.Dispose();
        Sphere.Dispose();
        Ground.Dispose();
        White.Dispose();
        Checker.Dispose();
        Bumps.Dispose();
    }
}
