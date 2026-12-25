# Frame Debugger

A frame capture lists what the renderer did for one frame: its passes in order with their time on the graphics card, and the draw calls in each. Use it to find out why an object is missing or drawn twice, which pass is slow, what broke a batch, or what a shadow map holds. The editor's window, scripts and the command line share the same data. To see one value of the whole scene in place of the lit picture, use a [debug view](DEBUG_VIEWS.md).

## Look at a frame in the editor

1. Open **View > Frame Debugger** and choose **Capture**. This works in the scene view and during Play, and includes the editor's own interface as the last pass.
2. Open a pass on the left and choose a draw, or go through the draws with **Previous** and **Next**. The picture shows the target as it was right after that draw.
3. Choose another image in the list above the picture: any target of the draw, such as its depth, or any texture bound for it. **Go to target** jumps to the last draw that wrote an image, such as a shadow map, the screen normals, the reflections or a bloom level.
4. Set the channel and the values shown black and white. **Fit** spreads the range that the image has. **Gamma** encodes light for the screen; leave it off to read values such as normals. Hold the pointer over the picture to read the value of a pixel. **Slice** chooses a layer of an array or cube, or the depth of a volume.

The details beside the picture give the pipeline, triangles, instances, mesh, material, blending, depth test, culling and targets. Click a node to select it in the hierarchy. **Not batched because of** says why the draw is not part of the one before it, such as another material.

The scene goes on while the window is open. When the frame no longer has the chosen draw, because it left the view or its pass does not run every frame, the window asks you to capture again. Pause the game to hold a frame.

## Print a breakdown from a game

```csharp
public sealed class Breakdown : Behaviour
{
    public async void Print()
    {
        var frame = await App.CaptureFrame();
        foreach (var pass in frame.Passes) Log.Info($"{pass.Name}: {pass.GpuMs:F2} ms, {pass.DrawCalls} draw calls");
        Log.Info($"{frame}"); // Or the whole tree as text.
    }
}
```

`App.CaptureFrame()` records the next frame and returns its `FrameReport` a few frames later. If the behaviour is destroyed first, the wait ends as for `App.Delay`.

| Member | Meaning |
| --- | --- |
| `FrameReport.Passes`, `AllPasses`, `Find(name)` | The outermost passes, every pass, and the first of a name |
| `FrameReport.Draws` | Everything the frame drew, dispatched and copied, in order |
| `FrameReport.GpuMs`, `DrawCalls`, `Triangles` | Totals of the frame |
| `FramePass.GpuMs` | Milliseconds with the passes inside, or null when it was not measured |
| `FramePass.Passes`, `Draws`, `AllDraws` | The passes inside, its own draws, and both together |
| `FrameDraw.Nodes`, `Mesh`, `Material` | The nodes it drew, one per instance, and the asset keys of the first one. Draws of sprites, sprite rigs, tilemaps and water name none |
| `FrameDraw.Pipeline`, `State`, `Targets`, `Textures` | How and where it drew. A game sees the material's textures; the editor sees every binding. `MissingLevels` counts the larger mip levels that a [streamed](TEXTURE_STREAMING.md) texture did not have in memory |
| `FrameDraw.Instances`, `Triangles`, `IsIndirect` | The size of the draw. For an indirect one, such as grass, only the graphics card knows |
| `FrameDraw.SplitReason` | Why it is not part of the draw before it |

A scene with several views has a pass for each, named after its camera's node, with the view's own passes inside. A capture keeps the nodes it names alive, so drop it when you are done.

[`FrameBreakdownScript`](../samples/Sandbox/Scenes/FrameBreakdownScript.cs) in the Sandbox's scripting scene prints the frame with **F1**.

## Capture from the command line

```powershell
& $editor call $project frame_capture '{"scene":"Main","frames":30}'
& $editor call $project frame_capture '{"passesOnly":true}'
& $editor call $project frame_capture '{"output":"Shadow.png","target":"Shadow map 0"}'
& $editor call $project frame_capture '{"output":"Half.png","draw":14}'
& $editor call $project frame_capture '{"output":"Normals.png","pass":"Opaque","texture":"Normal map"}'
```

`frame_capture` plays the scene to a frame in a process of its own, holds it there and returns the capture as JSON. The same scene and frame give the same draws every time. With `output` it also saves one image as a PNG: the one named by `target` or `texture`, after the draw given by `draw` or after the last draw of `pass` that has it. `images` in the result lists the targets. `channel`, `min`, `max`, `gamma` and `slice` work as in the window. All of these need `output`. A depth image spreads the range that it has unless you set `min` and `max`. The state and textures are listed for the draw of the image only.

## How the picture after a draw is made

The renderer draws the frame again and, right after the chosen draw, interrupts the pass, copies the image and goes on. Copies of every target after every draw would take gigabytes for a large scene. A picture therefore arrives a few frames after you choose a draw, and shows the scene as it is then. Multisampled colours are averaged, and depth shows the first sample. What a pass has not drawn yet is black.

Images in an integer format cannot be shown.

## Cost

A frame that nobody captures runs the same code as before: the draws go straight to the driver. For a capture, the renderer exchanges the table of Vulkan functions for one that takes notes, for as long as it records that frame.

The editor also follows every image and descriptor that the renderer makes, so that it can show them. A game can do the same with `ApplicationOptions.FrameDebugger`. Without it a capture has everything but the pictures and the full list of bound textures.

## In the browser

`App.CaptureFrame()` returns the passes that the WebGPU player ran, with the pipeline, instances and triangles of each draw. `GpuMs`, `Mesh`, `Material`, `State` and `SplitReason` are null, and `Nodes`, `Targets` and `Textures` are empty. The page does not know them. There are no pictures of targets.
