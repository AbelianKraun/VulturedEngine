using System.Diagnostics;
using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly string[] SculptModes = ["Raise", "Lower", "Smooth", "Flatten", "Set height", "Ramp", "Noise", "Sharpen", "Stamp"];
    private static readonly string[] FalloffCurves = ["Smooth", "Linear", "Dome", "Peak"];

    private bool _sculptMode;
    private int _sculptBrush;
    private int _falloffCurve;
    private float _sculptSpeed = 2;
    private float _sculptHeight;
    private float _noiseScale = 8;
    private int _noiseSeed;
    private string? _stampImage;
    private float _stampHeight = 2;
    private float _stampRotation;
    /// <summary>The stroke of a sculpting brush under way.</summary>
    private TerrainStroke? _terrainStroke;
    /// <summary>The stroke under way of the brush that paints, cuts holes or scatters. Only one of the two is open at a time.</summary>
    private BrushStroke? _brushStroke;
    private float _sculptTime;
    private float _flattenHeight;
    private (Vector2 From, Vector2 To)? _ramp;
    private int _resizeSamples;
    private float _resizeSize;
    private bool _keepGround = true;
    private string _heightmapPath = "Exports/Heightmap.png";
    private bool _replaceHeightmap;

    private TerrainBrushMode SculptBrush => (TerrainBrushMode)_sculptBrush;

    private void DrawTerrainSculpt(LandscapeSettings current)
    {
        if (EditorWidgets.CheckProperty("Sculpt the ground", ref _sculptMode) && _sculptMode)
        {
            (_scatterMode, _holeMode, _terrainPaint) = (false, false, true);
            (_texturePaintEnabled, _tileTool) = (false, null);
        }
        if (_sculptMode)
        {
            EditorWidgets.Combo("Sculpting brush", ref _sculptBrush, SculptModes);
            EditorWidgets.Combo("Falloff curve", ref _falloffCurve, FalloffCurves);
            switch (SculptBrush)
            {
                case TerrainBrushMode.Raise or TerrainBrushMode.Lower:
                    EditorWidgets.DragFloat("Metres per second", ref _sculptSpeed, 0.05f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
                    ImGui.TextWrapped("Hold left mouse. Ctrl does the opposite, Shift smooths.");
                    break;
                case TerrainBrushMode.Noise:
                    EditorWidgets.DragFloat("Metres per second", ref _sculptSpeed, 0.05f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
                    EditorWidgets.DragFloat("Noise scale (m)", ref _noiseScale, 0.1f, 0.01f, 10000, flags: ImGuiSliderFlags.AlwaysClamp);
                    EditorWidgets.InputInt("Noise seed", ref _noiseSeed);
                    ImGui.TextWrapped("Hold left mouse. Shift smooths.");
                    break;
                case TerrainBrushMode.SetHeight:
                    EditorWidgets.DragFloat("Height (m)", ref _sculptHeight, 0.05f, -100000, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
                    ImGui.TextWrapped("Hold left mouse. Ctrl+click takes the height under the pointer, Shift smooths.");
                    break;
                case TerrainBrushMode.Flatten:
                    ImGui.TextWrapped("Hold left mouse. The ground goes to the height where you pressed. Shift smooths.");
                    break;
                case TerrainBrushMode.Ramp:
                    ImGui.TextWrapped("Drag from one end of the ramp to the other.");
                    break;
                case TerrainBrushMode.Stamp:
                    PickAsset("Stamp image", "None", ref _stampImage,
                        _assetFiles.Where(key => key.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
                    EditorWidgets.DragFloat("Stamp height (m)", ref _stampHeight, 0.05f, -10000, 10000, flags: ImGuiSliderFlags.AlwaysClamp);
                    EditorWidgets.DragFloat("Stamp rotation (°)", ref _stampRotation, 1, -360, 360, flags: ImGuiSliderFlags.AlwaysClamp);
                    ImGui.TextWrapped("Each click stamps once.");
                    break;
                default:
                    ImGui.TextWrapped("Hold left mouse. Shift smooths.");
                    break;
            }
        }
        if (current.SculptOf(ActiveEditLayer(current) ?? Guid.Empty) is { TileCount: > 0 } sculpt)
        {
            EditorWidgets.EmptyState($"{sculpt.TileCount} of {sculpt.TilesPerSide * sculpt.TilesPerSide} tiles sculpted");
            if (EditorWidgets.Action("Reset sculpting") && Renderer.Terrain is { } terrain) Try(() =>
            {
                Stroke(terrain).Apply((TerrainSculpt?)null);
                CommitTerrainStroke("Reset sculpting");
            });
        }
        if (EditorWidgets.TreeSection(EditorIcon.Mountain, "Resize terrain"))
        {
            var samples = _resizeSamples > 0 ? _resizeSamples : Renderer.Terrain?.Heightfield.Samples ?? current.Samples;
            var size = _resizeSize > 0 ? _resizeSize : current.Size;
            if (EditorWidgets.InputInt("New samples", ref samples)) _resizeSamples = samples;
            if (EditorWidgets.DragFloat("New size (m)", ref size, 1, 1, 100000, flags: ImGuiSliderFlags.AlwaysClamp)) _resizeSize = size;
            EditorWidgets.CheckProperty("Keep the ground in place", ref _keepGround);
            ImGui.SetItemTooltip("Cuts the ground off or carries its edge on. Off, the landscape stretches with the size.");
            if (EditorWidgets.Action("Resize")) Try(() =>
            {
                var resized = new LandscapeEditing(_assets).Resize(current, samples, size, _keepGround);
                new LandscapeEditing(_assets).Validate(resized);
                SetTerrain("Resize terrain", resized);
                // The open form still holds the former size.
                _terrainEdit?.Revert();
                (_resizeSamples, _resizeSize) = (0, 0);
            });
            ImGui.TreePop();
        }
        if (EditorWidgets.TreeSection(EditorIcon.Mountain, "Export heightmap"))
        {
            EditorWidgets.InputTextWithHint("##heightmapPath", "PNG, RAW or R16 file, relative to the project or absolute", ref _heightmapPath, 1024);
            EditorWidgets.CheckProperty("Replace the file", ref _replaceHeightmap);
            if (EditorWidgets.Action("Export 16-bit image") && Renderer.Terrain is { } drawn) Try(() =>
            {
                LandscapeEditing.Export(drawn.Heightfield, Path.Combine(_project.PathOnDisk, _heightmapPath), _replaceHeightmap);
                Report(FormattableString.Invariant($"Exported {_heightmapPath}: base height {drawn.Heightfield.MinHeight}, height {drawn.Heightfield.MaxHeight - drawn.Heightfield.MinHeight}"));
            });
            ImGui.TreePop();
        }
    }

    private TerrainStroke Stroke(Terrain terrain)
    {
        var layer = ActiveEditLayer(_editScene.Landscape);
        if (_terrainStroke is { } running && running.Owner == _editScene && running.Field == terrain.Heightfield && running.Layer == layer) return running;
        CommitTerrainStroke();
        var scene = _editScene;
        return _terrainStroke = new(scene, terrain.Heightfield, () => _graphics.ApplyTerrain(scene), layer);
    }

    /// <summary>The stroke that a touch of the painting, hole or scatter brush belongs to. Another action begins another stroke.</summary>
    private BrushStroke Touch(string name, bool settingsOnly = true)
    {
        if (_brushStroke is { } running && running.Owner == _editScene && running.Name == name) return running;
        CommitTerrainStroke();
        var start = Stopwatch.GetTimestamp();
        _brushStroke = new(_editScene, name, settingsOnly);
        RecordHistoryTime(start);
        return _brushStroke;
    }

    /// <summary>Ends the stroke under way, if there is one, with one step in the history.</summary>
    private void CommitTerrainStroke(string? name = null)
    {
        var (sculpted, brushed) = (_terrainStroke, _brushStroke);
        if (sculpted is null && brushed is null) return;
        (_terrainStroke, _brushStroke) = (null, null);
        var start = Stopwatch.GetTimestamp();
        if (sculpted?.Owner == _editScene) sculpted.Record(_history, name ?? $"Sculpt: {SculptModes[_sculptBrush].ToLowerInvariant()}");
        if (brushed?.Owner == _editScene) brushed.Record(_history);
        RecordHistoryTime(start);
    }

    private void SculptGround(Terrain terrain, Vector3 world, bool held)
    {
        var point = new Vector2(world.X, world.Z);
        var input = ImGui.GetIO();
        var mode = SculptBrush;
        if (_ramp is { } drawn) _ramp = drawn with { To = point };
        if (!held) return;
        var pressed = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (mode == TerrainBrushMode.SetHeight && input.KeyCtrl)
        {
            _sculptHeight = MathF.Round(world.Y, 3);
            return;
        }
        if (mode == TerrainBrushMode.Ramp)
        {
            if (pressed) _ramp = (point, point);
            return;
        }
        var brush = new TerrainBrush(mode, point, _brushRadius) { Falloff = _brushFalloff, Curve = (TerrainFalloff)_falloffCurve };
        if (mode == TerrainBrushMode.Stamp)
        {
            if (!pressed) return;
            if (_stampImage is not { } image) throw new InvalidOperationException("Choose a stamp image first.");
            Sculpt(brush with { Stamp = _assets.ReadStamp(image), Amount = _stampHeight, Rotation = _stampRotation });
            return;
        }
        if (pressed || _lastPaint is null) (_flattenHeight, _sculptTime) = (world.Y, 1 / 60f);
        else _sculptTime += MathF.Min(input.DeltaTime, 0.1f);
        // No more than one touch in a sixtieth of a second, whatever the display does.
        if (_sculptTime < 1 / 60f) return;
        var time = _sculptTime;
        _sculptTime = 0;
        if (input.KeyShift) brush = brush with { Mode = TerrainBrushMode.Smooth };
        else if (input.KeyCtrl && mode is TerrainBrushMode.Raise or TerrainBrushMode.Lower)
            brush = brush with { Mode = mode == TerrainBrushMode.Raise ? TerrainBrushMode.Lower : TerrainBrushMode.Raise };
        // A quick drag is filled in with a few touches on the way.
        var from = _lastPaint ?? point;
        var touches = Math.Clamp((int)MathF.Ceiling(Vector2.Distance(from, point) / MathF.Max(_brushRadius * 0.3f, 0.01f)), 1, 4);
        brush = brush.Mode switch
        {
            TerrainBrushMode.Raise or TerrainBrushMode.Lower or TerrainBrushMode.Noise =>
                brush with { Strength = _brushStrength, Amount = _sculptSpeed * time / touches, Scale = _noiseScale, Seed = _noiseSeed },
            TerrainBrushMode.SetHeight => brush with { Strength = Share(), Height = _sculptHeight },
            TerrainBrushMode.Flatten => brush with { Strength = Share(), Height = _flattenHeight },
            _ => brush with { Strength = Share() },
        };
        for (var touch = 1; touch <= touches; touch++) Sculpt(brush with { Center = Vector2.Lerp(from, point, touch / (float)touches) });
        _lastPaint = point;

        // So that holding the brush gets as far in a second at any frame rate.
        float Share() => 1 - MathF.Exp(-12 * _brushStrength * time / touches);

        void Sculpt(TerrainBrush brush)
        {
            var start = Stopwatch.GetTimestamp();
            Stroke(terrain).Apply(brush);
            Renderer.Timings.Add("CPU", "Terrain sculpting", Stopwatch.GetElapsedTime(start).TotalMilliseconds, includeWarmup: true);
        }
    }

    /// <summary>Builds the ramp that was dragged out and ends the stroke.</summary>
    private void ReleaseTerrainStroke()
    {
        if (_ramp is { } ramp && Editing && _editScene.Landscape is not null && Renderer.Terrain is { } terrain && ramp.From != ramp.To) Try(() =>
            Stroke(terrain).Apply(new TerrainBrush(TerrainBrushMode.Ramp, ramp.From, _brushRadius)
            {
                End = ramp.To, Falloff = _brushFalloff, Curve = (TerrainFalloff)_falloffCurve,
            }));
        _ramp = null;
        CommitTerrainStroke();
    }

    /// <summary>Shows on the ground what the brush reaches, and inside it where it has its full strength.</summary>
    private void DrawTerrainBrushPreview(Heightfield field, Vector2 point, Vector2 origin, Vector2 screenSize, ImDrawListPtr draw)
    {
        var square = _holeMode ? _squareHole : _sculptMode && SculptBrush == TerrainBrushMode.Stamp;
        var turn = Matrix3x2.CreateRotation(square && !_holeMode ? _stampRotation * (MathF.PI / 180) : 0);
        var center = _ramp?.From ?? point;
        Outline(center, _brushRadius, Color(Accent), 2);
        var full = _brushRadius * (1 - _brushFalloff);
        if (!_holeMode && full > 0) Outline(center, full, Color(Accent with { W = 0.45f }), 1);
        if (_ramp is not { } ramp || ramp.From == ramp.To) return;
        Outline(ramp.To, _brushRadius, Color(Accent), 2);
        var side = Vector2.Normalize(ramp.To - ramp.From);
        side = new Vector2(-side.Y, side.X) * _brushRadius;
        foreach (var edge in new[] { side, -side })
            Line(Enumerable.Range(0, 33).Select(i => Vector2.Lerp(ramp.From, ramp.To, i / 32f) + edge), Color(Accent), 2);

        void Outline(Vector2 middle, float radius, uint color, float width) => Line(square
            ? Enumerable.Range(0, 65).Select(i => middle + Vector2.Transform(Corner(i / 16 % 4, i % 16 / 16f) * radius, turn))
            : Enumerable.Range(0, 65).Select(i => middle + new Vector2(MathF.Cos(i * MathF.Tau / 64), MathF.Sin(i * MathF.Tau / 64)) * radius), color, width);

        static Vector2 Corner(int side, float along) => side switch
        {
            0 => new(along * 2 - 1, -1), 1 => new(1, along * 2 - 1), 2 => new(1 - along * 2, 1), _ => new(-1, 1 - along * 2),
        };

        void Line(IEnumerable<Vector2> points, uint color, float width)
        {
            Vector2? last = null;
            foreach (var ground in points)
            {
                var projected = _viewCamera.WorldToScreenPoint(new(ground.X, field.GetHeight(ground.X, ground.Y), ground.Y), screenSize);
                Vector2? next = projected.Behind ? null : origin + projected.Position;
                if (last is { } start && next is { } end) draw.AddLine(start, end, color, width * Scale);
                last = next;
            }
        }
    }
}
