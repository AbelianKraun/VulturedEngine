# Audio

Every sound plays on a **bus** of the mixer, and the buses play into one another up to **Master**. Music streams from its file, acoustic zones make caves echo, and walls muffle what is behind them. The same scripts run on desktop and in the browser.

## Play a sound

The **Audio source** component plays a clip from `Assets/` when its node enters the scene. **Mixer bus** says where it plays. A WAV loads whole; OGG, MP3, FLAC, Opus and M4A files stream, and so does a WAV with **Stream** on. From a script:

```csharp
App.PlaySoundEffect("click.wav", bus: AudioMixer.UiBus);

var alarm = App.PlaySound(App.CreateSound(ToneSynth.Beep(880, 0.25f)), position: Node.WorldMatrix.Translation, loop: true);
alarm.LowPass = 1200;

var radio = App.GetAudioSource(radioNode)!;   // the voice of an Audio source component
radio.Bus = "Radio";
```

A script that changes `node.Components` with another `Audio` changes the playing sound. The settings set the voice again, so change one or the other.

Sounds with a position pan and fall with distance. A mono clip or any stream can have one; a stereo WAV that is loaded whole plays flat.

## The mixer

A project starts with Master, Music, SFX, Voice and UI. **View → Mixer** edits the buses: add, rename, remove, and choose what each one plays into. During Play the panel shows the level of every bus and changes the running game; **Keep in project** saves what you hear. Renaming a bus does not rename it in scenes: a source whose bus is missing plays on Master.

```csharp
var music = App.Mixer[AudioMixer.MusicBus];
music.Volume = 0.8f;
music.LowPass = 900;                          // Hz, 0 is off
music.Solo = true;                            // only solo buses, and those below them, are heard
App.Mixer.Add("Footsteps", parent: AudioMixer.SfxBus);
App.Mixer.Remove("Footsteps");                // its sounds go to Master
var level = App.Mixer.Master.Peak;            // 1 is full scale; Rms is the average
```

Changes from a script last until the game ends.

| Setting | Effect |
| --- | --- |
| `Volume`, `Muted`, `Solo` | Loudness from 0 to 4. Solo is for listening and is not saved |
| `Pitch` | Speed and pitch of the sounds under the bus, from 0.1 to 4 |
| `LowPass`, `HighPass` | Cut the treble or the bass at 12 dB per octave |
| `Reverb` | `Mix`, `Decay` in seconds and `Damping` of the treble |
| `Compressor` | Lowers what is over `Threshold` by `Ratio`, with `Attack`, `Release` and `Makeup`. `AudioCompressorSettings.Limiter()` lets nothing over |
| `Ducking` | Buses that turn this one down while they play, with the volume that is left and the fade times |

A sound goes through the high-pass, the low-pass, the compressor, the reverb and the volume, in this order.

### Volumes in a settings menu

`UserVolume` is the player's own factor on top of `Volume`. It is saved in [`App.Settings`](SAVES.md) and comes back the next time the game starts:

```csharp
slider.Value = App.Mixer[AudioMixer.MusicBus].UserVolume;
slider.ValueChanged += value => App.Mixer[AudioMixer.MusicBus].UserVolume = value;
```

### Snapshots

A snapshot is a set of changes on top of the buses, for a pause menu or a dive under water. Its volumes and pitches multiply those of the buses, and the stronger filter wins.

```csharp
App.Mixer.SetSnapshot(new()
{
    Name = "Paused",
    Buses = { [AudioMixer.MusicBus] = new() { Volume = 0.5f, LowPass = 600 }, [AudioMixer.SfxBus] = new() { Volume = 0 } },
});
App.Mixer.TransitionTo("Paused", 0.4f);       // seconds
App.Mixer.TransitionTo(null, 0.4f);           // back to the buses
```

While the listener is under water, the snapshot named `Underwater`, or a built-in one that muffles the sound, comes on top of the one you chose. See [Underwater](UNDERWATER.md#sound).

Transitions run in real time, so they work while `App.Time.Scale` is 0. The panel makes snapshots too, and tries them during Play.

### Ducking

```csharp
App.Mixer[AudioMixer.MusicBus].Ducking = [new() { By = AudioMixer.VoiceBus, Volume = 0.25f, Attack = 0.1f, Release = 0.6f }];
```

## Music

`App.Music` plays one file at a time and crossfades to the next. It belongs to the game, so the music goes on while scenes change; asking for the track that already plays changes nothing. `Play` also ends a pause.

```csharp
var theme = App.Music.Play("Audio/theme.ogg", new() { LoopStart = 2, LoopEnd = 58, Crossfade = 1.5f });
theme.Volume = 0.7f;
theme.Seek(30);
App.Music.Pause();
App.Music.Resume();
App.Music.Stop(2);                            // fades out in two seconds
```

What lies before `LoopStart` is an intro that plays once. `LoopEnd` 0 is the end of the file. `App.Music.Current` gives the position and the duration. A file that does not play ends, so read its `Error` on the track that `Play` returned. `App.OpenAudioStream(key)` streams a file for an `AudioSource` of your own; dispose the source and then the stream.

## Acoustic zones

The **Acoustic zone** component is a box or a sphere. While the listener, which is the main camera, is inside, the sounds with a position echo and lose their treble. Music and flat sounds stay as they are. **Blend** is the width in metres of the border where the effect grows. Where zones overlap, the one with the higher **Priority** wins.

```csharp
var cave = new Node("Cave") { Components = new() { AcousticZone = new() { Size = new(10, 4, 14), Blend = 2, ReverbMix = 0.5f, ReverbDecay = 3 } } };
App.Spawn(cave);
var zone = App.GetAcousticZone(cave)!;
zone.Settings = zone.Settings with { LowPass = 2500 };
```

`App.Audio.Surroundings` is what the zones do now.

## Occlusion

Turn on **Occlusion** on an Audio source, or set `source.Occlusion = new() { Volume = 0.4f, LowPass = 900 }`. A ray goes from the listener to the sound every frame. While a body blocks it, the volume and the treble fall; `source.Obstruction` says how far. Triggers, the bodies of the sound's own node and those around the listener do not block. **Occlusion layers** chooses the physics layers that do.

## What each platform does

The desktop mixes in managed code at 48 kHz stereo and gives the result to OpenAL Soft. The browser builds the same tree of buses with Web Audio.

| | Desktop | Browser |
| --- | --- | --- |
| Buses, snapshots, ducking, filters, meters | Yes | Yes. Ducking and transitions step once a frame |
| Reverb | Comb and all-pass filters | A convolution with generated noise: same decay and level, another colour |
| Compressor | Yes | `DynamicsCompressorNode`: ratio up to 20, and its limiter can let a short peak over |
| Position | Stereo panning at constant power | HRTF, which places sounds better in headphones and is 2 to 4 dB louder |
| Loop points | To the sample | To the sample for WAV. Compressed files join within about a frame |
| Formats | WAV, OGG, MP3, FLAC, Opus, M4A | WAV and what the browser decodes. Use MP3 or M4A when old versions of Safari matter |
| Before the first click | Plays | Silent; loops and music start with the first click or key press |
| Video sound | On the bus of the **Video** component | The same |

Neither platform plays surround sound: every output is stereo.

Set the environment variable `VULTURED_MUTE=1` to run with silent speakers. The meters still move, so an automated run can check the mix. A run with `--deterministic` opens no device and mixes exactly the frames it simulates.

The Sandbox `audio` scene (`samples/Sandbox/Scenes/AudioScene.cs`) uses all of this. **N** changes track, **V** speaks over the music, **P** fades to a snapshot, **O** slides a pane in front of a radio, **C** walks into a cave and **B** solos the effects.
