namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private AudioSource? _audioPreview;
    private AudioStream? _audioPreviewStream;
    private string? _audioPreviewKey;

    private void PlayAudioPreview(string key, float gain = 1, float pitch = 1)
    {
        StopAudioPreview();
        if (!Audio.IsAvailable) throw new InvalidOperationException("No audio output is available.");
        try
        {
            _audioPreviewStream = _assets.OpenAudioStream(key);
            _audioPreview = new AudioSource(Audio, _audioPreviewStream) { Gain = gain, Pitch = pitch, Bus = AudioMixer.MasterBus };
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
        _audioPreviewStream?.Dispose();
        _audioPreview = null;
        _audioPreviewStream = null;
        _audioPreviewKey = null;
    }
}
