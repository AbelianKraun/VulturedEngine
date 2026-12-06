using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using Vultured.Editor;
using StbImageSharp;

namespace Vultured;

public sealed class BuildBrandingTests
{
    private static BuildIcons Icons() => new(new ImageResult
    {
        Width = 2,
        Height = 1,
        Data = [230, 15, 30, 255, 40, 50, 60, 128],
    });

    [Fact]
    public void IcoDirectoryPointsToSquareRgbaImages()
    {
        using var buffer = new MemoryStream();
        Icons().WriteIco(buffer);
        buffer.Position = 0;
        using var reader = new BinaryReader(buffer);
        Assert.Equal(0, reader.ReadUInt16());
        Assert.Equal(1, reader.ReadUInt16());
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        Assert.Equal(sizes.Length, reader.ReadUInt16());
        var next = 6 + 16 * sizes.Length;
        foreach (var size in sizes)
        {
            Assert.Equal(size % 256, reader.ReadByte());
            Assert.Equal(size % 256, reader.ReadByte());
            Assert.Equal(0, reader.ReadUInt16());
            Assert.Equal(1, reader.ReadUInt16());
            Assert.Equal(32, reader.ReadUInt16());
            var length = reader.ReadInt32();
            Assert.Equal(next, reader.ReadInt32());
            CheckPng(buffer.GetBuffer().AsSpan(next, length), size);
            next += length;
        }
        Assert.Equal(buffer.Length, next);
    }

    [Fact]
    public void IcnsChunksUseBigEndianLengthsAndMatchingPngSizes()
    {
        using var buffer = new MemoryStream();
        Icons().WriteIcns(buffer);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        Assert.Equal("icns", Encoding.ASCII.GetString(bytes[..4]));
        Assert.Equal(bytes.Length, BinaryPrimitives.ReadInt32BigEndian(bytes[4..]));
        (string Type, int Size)[] expected =
            [("icp4", 16), ("icp5", 32), ("icp6", 64), ("ic07", 128), ("ic08", 256), ("ic09", 512), ("ic10", 1024)];
        var next = 8;
        foreach (var (type, size) in expected)
        {
            Assert.Equal(type, Encoding.ASCII.GetString(bytes.Slice(next, 4)));
            var length = BinaryPrimitives.ReadInt32BigEndian(bytes[(next + 4)..]);
            CheckPng(bytes.Slice(next + 8, length - 8), size);
            next += length;
        }
        Assert.Equal(bytes.Length, next);
    }

    [Fact]
    public void InfoPlistRoundTripsBundleMetadataAndKeepsNumericVersions()
    {
        var branding = new BuildBranding("Orbit & <Friends>", new(Version: "2.3.4-beta.1", BundleId: "com.example.orbit",
            Copyright: "© Studio & Co."));
        var plist = XDocument.Parse(branding.CreateInfoPlist(hasIcon: true).ToString());
        var items = plist.Root!.Element("dict")!.Elements().ToArray();
        var keys = items.Chunk(2).ToDictionary(pair => pair[0].Value, pair => pair[1].Value);
        Assert.Equal("Orbit & <Friends>", keys["CFBundleDisplayName"]);
        Assert.Equal("Orbit & -Friends-", keys["CFBundleExecutable"]);
        Assert.Equal("com.example.orbit", keys["CFBundleIdentifier"]);
        Assert.Equal("2.3.4", keys["CFBundleShortVersionString"]);
        Assert.Equal("2.3.4", keys["CFBundleVersion"]);
        Assert.Equal("APPL", keys["CFBundlePackageType"]);
        Assert.Equal("AppIcon.icns", keys["CFBundleIconFile"]);
        Assert.Equal("© Studio & Co.", keys["NSHumanReadableCopyright"]);
        Assert.DoesNotContain(branding.CreateInfoPlist(hasIcon: false).Descendants("key"),
            key => key.Value == "CFBundleIconFile");
    }

    [Fact]
    public void DesktopFileEscapesPathsAndPreventsAdditionalKeysInDescription()
    {
        var branding = new BuildBranding("Orbit", new(Description: "Orbit\nTerminal=true"));
        var entry = branding.CreateDesktopFile("/opt/My Games/Orbit $100%", "/opt/My Games/icon.png");
        Assert.Contains("Comment=Orbit\\nTerminal=true\n", entry);
        Assert.Contains("Exec=\"/opt/My\\sGames/Orbit\\s\\\\$100%%\"\n", entry);
        Assert.Contains("Icon=/opt/My\\sGames/icon.png\n", entry);
    }

    [Theory]
    [InlineData("linux-x64")]
    [InlineData("osx-arm64")]
    public void PackageMovesAppHostAndWritesThePlatformLayout(string rid)
    {
        var staging = Directory.CreateTempSubdirectory("vultured-branding-tests-");
        try
        {
            const string app = "Orbit App";
            const string bundleId = "com.example.orbit";
            var branding = new BuildBranding(app, new(BundleId: bundleId));
            var mac = rid == "osx-arm64";
            var contents = Path.Combine(staging.FullName, app + ".app", "Contents");
            var payload = mac ? Directory.CreateDirectory(Path.Combine(contents, "MacOS")).FullName : staging.FullName;
            var appHost = Path.Combine(payload, PlayerPublish.Executable(rid));
            File.WriteAllText(appHost, "apphost marker");
            var relative = branding.Package(rid, staging.FullName, staging.FullName, payload, Icons());
            Assert.False(File.Exists(appHost));
            Assert.Equal("apphost marker", File.ReadAllText(Path.Combine(staging.FullName, relative)));

            if (mac)
            {
                Assert.Equal(Path.Combine(app + ".app", "Contents", "MacOS", app), relative);
                Assert.True(File.Exists(Path.Combine(contents, "Info.plist")));
                Assert.True(File.Exists(Path.Combine(contents, "Resources", "AppIcon.icns")));
            }
            else
            {
                Assert.Equal(app, relative);
                var desktop = File.ReadAllText(Path.Combine(staging.FullName, bundleId + ".desktop"));
                Assert.Contains("Name=Orbit\\sApp", desktop);
                CheckPng(File.ReadAllBytes(Path.Combine(staging.FullName, "share", "icons", "hicolor", "256x256",
                    "apps", bundleId + ".png")), 256);
            }
        }
        finally { staging.Delete(recursive: true); }
    }

    private static void CheckPng(ReadOnlySpan<byte> bytes, int size)
    {
        var image = ImageResult.FromMemory(bytes.ToArray(), ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((size, size), (image.Width, image.Height));
        Assert.Equal(0, image.Data[3]);
        var middle = size / 2 * size * 4;
        Assert.Equal(new byte[] { 230, 15, 30, 255 }, image.Data[middle..(middle + 4)]);
        var last = middle + (size - 1) * 4;
        Assert.Equal(new byte[] { 40, 50, 60, 128 }, image.Data[last..(last + 4)]);
    }
}
