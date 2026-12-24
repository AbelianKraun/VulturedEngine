# Photo mode, pictures and video clips

A **Photo mode** component gives the player a camera of their own: the game stands still, the camera flies or circles around the player, and a panel changes the look of the picture and saves it. `App.Captures` takes pictures and records video from a script, with or without the photo mode.

Everything here works on desktop, in the editor's Play and in the browser, which [offers the files as downloads](#in-the-browser).

## Add the photo mode

Add the component to any node of the scene, or call one method:

```csharp
App.PhotoMode.Enable(new()
{
    OpenKey = Key.F10, OpenAction = "Photo", SubjectNode = Node.Id.ToString(), MaxDistance = 8,
    Logo = "Textures/logo.png",
});
```

| Setting | What it does |
| --- | --- |
| `OpenKey`, `OpenAction` | The key and the [input action](INPUT.md) that open and close it. A gamepad needs an action. |
| `TimeScale` | The speed of the game meanwhile: 0 stands still, 0.1 is slow motion. |
| `SubjectNode`, `SubjectHeight` | The player's node: what the camera circles around, and what the panel can hide or put in another pose. |
| `MaxDistance` | How far the camera may go from the subject, or from its first place without one. |
| `CollisionRadius`, `CollisionLayers` | How far the camera stays from colliders. 0 lets it pass. |
| `MoveSpeed` | Metres per second. Shift is faster. |
| `AllowHideSubject`, `AllowPoses`, `AllowClips` | Leave rows out of the panel. |
| `Logo` | An image the player can put on the picture. |
| `Folder` | `Pictures` for the player's own folders, `Saves` for `Captures` beside the [saved games](SAVES.md). |

`Enable` in a script holds on when another scene loads. A component ends with its scene.

## What the player does

| | Keyboard and mouse | Gamepad |
| --- | --- | --- |
| Look around | Drag | Right stick |
| Move | W A S D, Q and E | Left stick, triggers |
| Zoom, or come closer in orbit | Wheel | Panel |
| Focus on something | Click it | Panel |
| Hide the panel | H | Y |
| Take a picture | P | X |
| Use the panel | Mouse, or arrows and Enter | D-pad and A |
| Close | Escape or the opening key | B or the opening action |

The panel has four pages: **Camera** (fly or orbit, distance, field of view, roll, hide the player, step the pose), **Look** (exposure, filter, vignette, depth of field), **Frame** (border, cinema bars, instant photo, logo) and **Picture** (size up to four times the screen, supersampling, video).

While it is open, the HUD is not drawn and `App.Input` and `App.InputBindings` read nothing. A script that asks `Input.Keyboards` for keys still sees them, so check `App.PhotoMode.IsOpen` there. Closing gives the camera, the player's visibility and the speed of the game back. If a script changed `App.Time.Scale` meanwhile, its value stays. The scene's own post-processing never changes: `Look` goes over the result of the post volumes for this one camera.

Text and pictures in the world, such as a world canvas or world text, are part of the scene and stay in the photo.

## Change the panel

The rows are those of the [settings menu](PLAYER_SETTINGS.md), so a game adds its own in the same way:

```csharp
App.PhotoMode.Section(PhotoMode.FramePage).AddToggle("mine.date", "Date").Changed += on => ...;
App.PhotoMode.Section(PhotoMode.CameraPage).Remove("camera.roll");
App.PhotoMode.Find("subject.hide")!.Visible = false;
App.PhotoMode.RemoveSection(PhotoMode.FramePage);

App.PhotoMode.Filters.Add(new("Night", new() { Saturation = 0.4f, Temperature = -0.5f, Contrast = 1.2f }));

App.PhotoMode.Built += screen =>
{
    screen.Side.HorizontalAlign = Align.Start;
    screen.Title.Text = "Snapshots";
};
```

Keys of the ready-made rows: `camera.mode`, `camera.distance`, `camera.fov`, `camera.zoom`, `camera.roll`, `camera.reset`, `subject.hide`, `subject.pose`, `look.exposure`, `look.filter`, `look.strength`, `look.vignette`, `focus.on`, `focus.distance`, `focus.aperture`, `frame.style`, `frame.width`, `frame.logo`, `frame.corner`, `picture.size`, `picture.smooth` and `clip.record`. `App.PhotoMode.Text` holds the words around them.

## Drive it from a script

```csharp
App.PhotoMode.Open();
App.PhotoMode.Camera.Mode = PhotoCameraMode.Orbit;
App.PhotoMode.Camera.Distance = 3;
App.PhotoMode.Camera.Roll = 0.2f;
App.PhotoMode.Look = App.PhotoMode.Look with { Filter = "Warm", Vignette = 0.3f };
App.PhotoMode.FocusAt(new(0.5f, 0.5f));
var picture = await App.PhotoMode.TakePicture();
App.PhotoMode.Close();
```

`OpenChanged` tells when it opens and closes.

## Take a picture without the photo mode

```csharp
var result = await App.Captures.TakePicture(new()
{
    Width = 3840, Height = 2160, Supersampled = true,
    Frame = new() { Style = PhotoFrameStyle.Border, Logo = "Textures/logo.png", Caption = "Level 3" },
});
Log.Info(result.Path);
```

- A picture is a PNG of the scene without the HUD. `IncludeHud` saves the screen as it is, at its own size.
- Without `Width` and `Height` it has the size of the window times `Scale`.
- A picture of another size than the window's is drawn at that size for eight frames, so that fog, clouds and reflections settle; the window shows it shrunk meanwhile. A size that the graphics card cannot hold becomes smaller, with a warning. The largest is an 8K frame, or 3840 by 2160 with supersampling.
- `App.Captures.Directory` sends every file to a folder of your choice. A name that is taken gets a number.
- `PictureSaved`, `ClipSaved` and `Failed` tell what became of each file, also of those the player asked for.

For the thumbnail of a saved game, take a small picture and pass the bytes of its file to `Save`.

## Record video

```csharp
App.Captures.StartClip(new() { Height = 1080, FrameRate = 60 });
...
var clip = await App.Captures.StopClip();

// Or hold the last half minute in memory, and save it after something worth keeping.
App.Captures.KeepLast(30);
...
await App.Captures.SaveLast();
```

A clip shows the game's picture with its HUD (`IncludeHud`), at the size and rate you choose, with the sound of the mixer (`Audio`). It goes on through scene changes. Muting the output does not mute a clip.

**Formats.** `Auto` takes the first of these that the computer can write: MP4 with H.264, WebM with VP9, MP4 with MPEG-4, a folder of PNG pictures with `audio.wav`. H.264 comes from the graphics card (NVENC, AMF, Quick Sync), from Windows or from OpenH264, all through the FFmpeg libraries that Vultured ships for its video player. The builds that `tools/build-native-unix.sh` makes for Linux and macOS have none of these encoders but MPEG-4, so `Auto` writes that there; for H.264 build FFmpeg with an encoder for it.

**Cost.** The graphics card copies each frame into one of eight buffers and a thread of its own encodes them. The game never waits: when all buffers are full, the clip loses a frame and `Stats.DroppedFrames` counts it. `Stats` also tells how long a frame takes from the game's thread and in the encoder. Measured in the Sandbox's `post` scene, on a computer busy with other work, with a GeForce RTX 3060 behind a PCIe 3.0 x4 link, encoding with NVENC:

| Recording | Game's thread, per recorded frame | Encoder's thread, per recorded frame | Median frame of the game at 1080p |
| --- | --- | --- | --- |
| None | | | 7.1 ms |
| 720p at 30 | 0.03 ms | 4 to 5 ms | 7.4 ms |
| 1080p at 60 | 0.01 ms | 7 to 8 ms | 9.5 to 11.7 ms |
| 1440p at 60 | 0.01 ms | 10 to 14 ms | 15.6 to 20.1 ms |

The rest of the cost is the copy over the bus, on the graphics card: 8 MB for each 1080p frame, which that narrow link moves in 2 to 3 ms. The line **Clip capture** of the renderer's timings shows it. A repeatable run (`--deterministic`) waits for the encoder instead of dropping frames.

**The last seconds.** `KeepLast` holds encoded video, about 2 MB per second at 1080p and 60 frames. A saved file begins at a key frame, so it may hold up to a second more than you asked for.

## In the browser

The photo mode and `App.Captures` have the same names and give the same pictures. The differences:

- Each file goes to the player's downloads, and `CaptureResult.Path` is only its name. `Folder` and `Directory` have no meaning. After the first few, a browser may ask the player whether the page may download more.
- MediaRecorder encodes the clips. `Auto` gives MP4 where the browser writes it and WebM elsewhere. `Images` fails with an error.
- A clip has sound only when the player has clicked or pressed a key before it starts, because browsers keep a page silent until then.
- `KeepLast` runs two recordings in turns, since the browser gives no access to single frames. A saved file holds between one and two times the seconds you asked for, and less at first and right after a save.
- `Stats` counts frames but knows neither dropped frames nor times.
- The browser draws no depth of field, so those rows are faded.
- A clip stands still while the page is in the background, as the game does.
- The function keys reach the game. F5, F11 and F12 keep their meaning in the browser too.

## Example

`PhotoStation` in `samples/Sandbox/Scenes/PostScene.PhotoMode.cs` sets up the photo mode of the Sandbox's `post` scene with a filter and a row of its own (O opens it), and records clips (Y).
