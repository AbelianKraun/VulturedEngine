#if !VULTURED_DISTRIBUTION
using ImGuiNET;
#endif

namespace Vultured;

/// <summary>Owns the players created by one running scene.</summary>
public sealed class VideoService : IDisposable
{
    private readonly GraphicsDevice? _graphics;
    private readonly Renderer? _renderer;
    private readonly AudioDevice? _audio;
    private readonly List<VideoPlayer> _players = [];
    private readonly List<VideoPlayer> _updating = [];
    private bool _disposed;

    internal VideoService(GraphicsDevice? graphics = null, Renderer? renderer = null, AudioDevice? audio = null)
    {
        _graphics = graphics;
        _renderer = renderer;
        _audio = audio;
    }

    /// <summary>Creates a paused player. Metadata and its first frame become available asynchronously.</summary>
    public VideoPlayer Open(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        path = System.IO.Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("Video file does not exist.", path);
        var player = new VideoPlayer(path, _graphics, _renderer, _audio);
        _players.Add(player);
        return player;
    }

    /// <summary>Unbinds, closes and removes a player owned by this scene.</summary>
    public bool Remove(VideoPlayer player)
    {
        if (!_players.Remove(player)) return false;
        player.Dispose();
        return true;
    }

    internal void Update(double elapsed)
    {
        // An end-of-stream callback can open or remove players.
        _updating.AddRange(_players);
        try
        {
            foreach (var player in _updating) player.Update(elapsed);
        }
        finally { _updating.Clear(); }
        _players.RemoveAll(static player => player.IsDisposed);
    }

    internal bool HasPlayers => _players.Count > 0;

#if !VULTURED_DISTRIBUTION
    internal void DrawStats()
    {
        foreach (var player in _players)
        {
            ImGui.TextUnformatted(System.IO.Path.GetFileName(player.Path));
            if (player.Error is { } error) ImGui.TextWrapped(error);
            else ImGui.TextUnformatted($"{player.Position:F2} / {player.Duration:F2} s | {player.PlaybackRate:F2}x | {(player.UsesAudioClock ? "Audio clock" : "Wall clock")}");
            ImGui.TextUnformatted($"Frames {player.PresentedFrames} | Dropped {player.DroppedFrames} | Buffered {player.BufferedFrames}");
        }
    }

#endif

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var player in _players) player.Dispose();
        _players.Clear();
    }
}
