using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>The page's <c>HTMLVideoElement</c>s (media.js); the renderer copies their pictures into textures.</summary>
internal sealed partial class WebVideo : IWebVideo
{
    public void Add(string id, string file, byte[] bytes) => AddVideo(id, file, bytes);
    public void Remove(string id) => RemoveVideo(id);
    public void Control(string id, bool playing, bool loop, float volume, float rate) => SetVideo(id, playing, loop, volume, rate);
    public void Seek(string id, double seconds) => SeekVideo(id, seconds);
    public double[] Read(string ids) => ReadVideos(ids);

    [JSImport("addVideo", "vulturedWeb")]
    private static partial void AddVideo(string id, string file, byte[] bytes);
    [JSImport("setVideo", "vulturedWeb")]
    private static partial void SetVideo(string id, bool playing, bool loop, float volume, float rate);
    [JSImport("seekVideo", "vulturedWeb")]
    private static partial void SeekVideo(string id, double seconds);
    [JSImport("readVideos", "vulturedWeb")]
    private static partial double[] ReadVideos(string ids);
    [JSImport("removeVideo", "vulturedWeb")]
    private static partial void RemoveVideo(string id);
}
