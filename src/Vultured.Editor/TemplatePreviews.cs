using System.Numerics;

namespace Vultured.Editor;

/// <summary>The preview images of the template cards, read on a worker and drawn from one texture.</summary>
internal sealed class TemplatePreviews(GraphicsDevice device, DebugUi ui) : IDisposable
{
    private const int Width = 320;
    private const int Height = 180;
    private const int Columns = 4;

    private readonly Dictionary<string, int> _cells = new(StringComparer.Ordinal);
    private Task<Dictionary<string, byte[]>>? _reading;
    private Texture? _texture;
    private nint _image;

    /// <summary>Reads the previews again. The cards show an icon until they are ready.</summary>
    public void Load(IEnumerable<ProjectTemplate> templates)
    {
        var files = templates.Select(template => template.PreviewFile).OfType<string>().Distinct().ToArray();
        _reading = Task.Run(() =>
        {
            var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                try
                {
                    using var stream = File.OpenRead(file);
                    var image = CookedTexture.ReadImage(stream);
                    images[file] = Fit(image.Data, image.Width, image.Height, Width, Height);
                }
                catch (Exception error) when (error is not OutOfMemoryException) { Log.Warning($"Template preview '{file}': {error.Message}"); }
            }
            return images;
        });
    }

    /// <summary>Draws the template's preview in a rectangle; false when it has none yet.</summary>
    public bool Draw(ImGuiNET.ImDrawListPtr list, ProjectTemplate template, Vector2 min, Vector2 max, float rounding)
    {
        if (_reading is { IsCompletedSuccessfully: true } done)
        {
            _reading = null;
            Upload(done.Result);
        }
        if (_texture is null || template.PreviewFile is not { } file || !_cells.TryGetValue(file, out var cell)) return false;
        var size = new Vector2(_texture.Width, _texture.Height);
        var corner = new Vector2(cell % Columns * Width, cell / Columns * Height);
        list.AddImageRounded(_image, min, max, (corner + new Vector2(.5f)) / size, (corner + new Vector2(Width - .5f, Height - .5f)) / size,
            0xffffffff, rounding);
        return true;
    }

    private void Upload(Dictionary<string, byte[]> images)
    {
        _cells.Clear();
        if (images.Count == 0) return;
        var width = Columns * Width;
        var height = (images.Count + Columns - 1) / Columns * Height;
        var pixels = new byte[width * height * 4];
        foreach (var (file, image) in images)
        {
            var cell = _cells.Count;
            _cells.Add(file, cell);
            for (var row = 0; row < Height; row++)
                image.AsSpan(row * Width * 4, Width * 4).CopyTo(pixels.AsSpan(((cell / Columns * Height + row) * width + cell % Columns * Width) * 4));
        }
        var previous = _texture;
        _texture = new Texture(device, width, height, pixels, name: "Template previews");
        if (previous is null) _image = ui.RegisterTexture(_texture);
        else
        {
            device.WaitIdle();
            ui.ReplaceTexture(_image, _texture);
            previous.Dispose();
        }
    }

    /// <summary>Scales an RGBA image to cover the target, cropping what sticks out, by averaging the pixels under each result.</summary>
    internal static byte[] Fit(byte[] source, int width, int height, int targetWidth, int targetHeight)
    {
        var scale = Math.Min((double)width / targetWidth, (double)height / targetHeight);
        var left = (width - targetWidth * scale) / 2;
        var top = (height - targetHeight * scale) / 2;
        var result = new byte[targetWidth * targetHeight * 4];
        for (var y = 0; y < targetHeight; y++)
        {
            var (y0, y1) = Range(top + y * scale, scale, height);
            for (var x = 0; x < targetWidth; x++)
            {
                var (x0, x1) = Range(left + x * scale, scale, width);
                int r = 0, g = 0, b = 0, a = 0;
                for (var row = y0; row < y1; row++)
                for (var column = x0; column < x1; column++)
                {
                    var at = (row * width + column) * 4;
                    r += source[at];
                    g += source[at + 1];
                    b += source[at + 2];
                    a += source[at + 3];
                }
                var count = (x1 - x0) * (y1 - y0);
                var to = (y * targetWidth + x) * 4;
                (result[to], result[to + 1], result[to + 2], result[to + 3]) = ((byte)(r / count), (byte)(g / count), (byte)(b / count), (byte)(a / count));
            }
        }
        return result;

        static (int From, int To) Range(double start, double length, int limit)
        {
            var from = Math.Clamp((int)start, 0, limit - 1);
            return (from, Math.Clamp((int)Math.Ceiling(start + length), from + 1, limit));
        }
    }

    public void Dispose() => _texture?.Dispose();
}
