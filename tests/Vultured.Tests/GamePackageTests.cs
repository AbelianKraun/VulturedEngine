using System.IO.Compression;
using System.Text.Json;

namespace Vultured.Tests;

/// <summary>An exported game read from files that are not in a folder.</summary>
public sealed class GamePackageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // As a compressed file inside an APK.
    public void A_game_opens_from_memory(bool seekable)
    {
        using var package = new GamePackage(Game(seekable));

        Assert.Equal("Phone game", package.Settings.Name);
        Assert.Equal("Main", package.StartScene(null));
        Assert.Equal("Second", package.StartScene("Second"));
        Assert.Throws<ArgumentException>(() => package.StartScene("Third"));
        Assert.Equal(["Crate"], package.ReadScene("Main").Root.Children.Select(node => node.Name));
        Assert.Equal([1, 2, 3], package.ReadScripts());
        Assert.Equal([4, 5], package.ReadShader("abc"));
        Assert.Null(package.ReadShader("unknown"));
    }

    [Fact]
    public void The_assets_of_a_game_come_from_the_pack_and_not_from_a_folder()
    {
        using var package = new GamePackage(Game(seekable: true));
        var assets = new ProjectAssets("no-such-folder", package.Pack);

        using var note = new StreamReader(assets.Open("notes/hello.txt"));
        Assert.Equal("Hello", note.ReadToEnd());
        Assert.Throws<FileNotFoundException>(() => assets.Open("notes/missing.txt"));
    }

    [Fact]
    public void Entries_are_read_side_by_side()
    {
        using var package = new GamePackage(Game(seekable: true));
        using var first = package.Pack.Open(PlayerPackage.Scripts);
        using var second = package.Pack.Open(PlayerPackage.Scripts);

        Assert.Equal(1, first.ReadByte());
        Assert.Equal(1, second.ReadByte());
        Assert.Equal(2, first.ReadByte());
    }

    [Fact]
    public void A_missing_file_is_named()
    {
        var files = Game(seekable: true);
        files.Files.Remove(PlayerPackage.Pack);
        var error = Assert.Throws<FileNotFoundException>(() => new GamePackage(files));
        Assert.Contains("game.pack", error.Message);
    }

    private static MemoryFiles Game(bool seekable)
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Crate"));
        using var cooked = new MemoryStream();
        CookedDocument.WriteScene(cooked, scene);

        using var pack = new MemoryStream();
        using (var zip = new ZipArchive(pack, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(PlayerPackage.SceneEntry("Main"), cooked.ToArray());
            Add(PlayerPackage.Scripts, [1, 2, 3]);
            Add(PackageEntries.ShaderEntry("abc"), [4, 5]);
            Add(PackageEntries.RawEntry("notes/hello.txt"), "Hello"u8.ToArray());

            void Add(string name, byte[] bytes)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                entry.Write(bytes);
            }
        }
        var settings = new PlayerSettings("Phone game", "Main", ["Main", "Second"], "1.0");
        return new MemoryFiles(seekable)
        {
            Files =
            {
                [PlayerPackage.Manifest] = JsonSerializer.SerializeToUtf8Bytes(settings, Workspace.Json),
                [PlayerPackage.Pack] = pack.ToArray(),
            },
        };
    }

    private sealed class MemoryFiles(bool seekable) : IPackageFiles
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Stream Open(string name)
        {
            if (!Files.TryGetValue(name, out var bytes)) throw new FileNotFoundException($"There is no '{name}'.");
            var stream = new MemoryStream(bytes, writable: false);
            return seekable ? stream : new ForwardStream(stream);
        }
    }

    private sealed class ForwardStream(Stream source) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
