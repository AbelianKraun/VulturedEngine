using System.Buffers.Binary;
using System.Text;
using StbImageSharp;

namespace Vultured.Editor;

internal sealed class BuildIcons(ImageResult image)
{
    public void WriteIco(Stream output)
    {
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        var images = sizes.Select(Png).ToArray();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            var dimension = (byte)(sizes[i] % 256);
            writer.Write(dimension);
            writer.Write(dimension);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(images[i].Length);
            writer.Write(offset);
            offset += images[i].Length;
        }
        foreach (var png in images) writer.Write(png);
    }

    public void WriteIcns(Stream output)
    {
        (string Type, int Size)[] formats =
            [("icp4", 16), ("icp5", 32), ("icp6", 64), ("ic07", 128), ("ic08", 256), ("ic09", 512), ("ic10", 1024)];
        var images = formats.Select(format => Png(format.Size)).ToArray();
        WriteHeader("icns", 8 + images.Sum(png => 8 + png.Length));
        for (var i = 0; i < formats.Length; i++)
        {
            WriteHeader(formats[i].Type, 8 + images[i].Length);
            output.Write(images[i]);
        }

        void WriteHeader(string type, int length)
        {
            Span<byte> header = stackalloc byte[8];
            Encoding.ASCII.GetBytes(type, header);
            BinaryPrimitives.WriteInt32BigEndian(header[4..], length);
            output.Write(header);
        }
    }

    public byte[] Png(int size)
    {
        var pixels = new byte[size * size * 4];
        var scale = size / (double)Math.Max(image.Width, image.Height);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        var left = (size - width) / 2;
        var top = (size - height) / 2;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var source = ((int)((y + 0.5) * image.Height / height) * image.Width
                + (int)((x + 0.5) * image.Width / width)) * 4;
            var target = ((y + top) * size + x + left) * 4;
            image.Data.AsSpan(source, 4).CopyTo(pixels.AsSpan(target, 4));
        }
        using var output = new MemoryStream();
        PngEncoder.Write(output, size, size, pixels);
        return output.ToArray();
    }
}
