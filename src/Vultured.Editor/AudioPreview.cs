namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private AudioSource? _audioPreview;
    private SoundBuffer? _audioPreviewBuffer;
    private string? _audioPreviewKey;

    private void PlayAudioPreview(string key, float gain = 1, float pitch = 1)
    {
        StopAudioPreview();
        if (!Audio.IsAvailable) throw new InvalidOperationException("No audio output is available.");
        try
        {
            _audioPreviewBuffer = SoundBuffer.Load(Audio, _assets.TextureFile(key));
            _audioPreview = new AudioSource(Audio, _audioPreviewBuffer) { Gain = gain, Pitch = pitch };
            _audioPreview.Play();
            _audioPreviewKey = key;
        }
        catch
        {
            StopAudioPreview();
            throw;
        }
    }

    private void StopAudioPreview()
    {
        _audioPreview?.Dispose();
        _audioPreviewBuffer?.Dispose();
        _audioPreview = null;
        _audioPreviewBuffer = null;
        _audioPreviewKey = null;
    }
}
