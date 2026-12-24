using System.Numerics;
using Vultured.Physics;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

namespace Vultured.Tests;

/// <summary>Game GUIs on objects in the world: what the player and scripts can do with them, and when they are drawn.</summary>
[Collection("Physics")]
public sealed class WorldCanvasTests
{
    private const float Frame = 1f / 60;
    private static readonly Vector2 Screen = new(1280, 720);
    private static readonly Vector2 Middle = Screen / 2;
    private static readonly Lazy<BakedFont> Font = new(() => new(File.ReadAllBytes(SystemFonts.FindDefault()), [16]));

    /// <summary>One metre square, 200 units a side, facing the camera from two metres away.</summary>
    private static readonly WorldCanvasSettings Plain = new() { Width = 1, Height = 1, PixelWidth = 200, PixelHeight = 200 };

    private sealed class Painter : IWorldCanvasPainter
    {
        public readonly List<WorldCanvas> Painted = [];
        public void Paint(WorldCanvas canvas) => Painted.Add(canvas);
    }

    /// <summary>A screen, a camera at the origin that looks along -Z, and the canvases of one scene.</summary>
    private sealed class Game
    {
        public readonly Scene Scene = new();
        public readonly Gui Gui = new(Font.Value);
        public readonly WorldUi World;
        public readonly Painter Painter = new();
        public bool Captured;

        public Game()
        {
            Scene.MainCamera.Position = Vector3.Zero;
            Scene.MainCamera.Yaw = Scene.MainCamera.Pitch = 0;
            World = new(Gui, () => Font.Value) { Painter = Painter };
            World.Add(Scene, null);
        }

        public Camera Camera => Scene.MainCamera;

        public WorldCanvas Add(Vector3 position, WorldCanvasSettings? settings = null, Widget? ui = null)
        {
            var node = Scene.CreateWorldCanvas("Screen", position, settings ?? Plain);
            var canvas = World.Get(node, Scene, null)!;
            canvas.Show(ui);
            return canvas;
        }

        public Node Wall(Vector3 position, float size = 4, uint layer = 1)
        {
            var data = WorldCanvasQuad.Create(size, size, 0);
            var node = new Node("Wall", Mesh.CreateHosted(data.Vertices.ToArray(), data.Indices.ToArray(), MeshUsage.Static), null) { LayerMask = layer };
            node.Transform.Position = position;
            return Scene.Root.Add(node);
        }

        public void Step(Action<GuiInput>? input = null)
        {
            var events = new GuiInput();
            input?.Invoke(events);
            World.Route(events, Screen, Captured, Camera);
            Gui.Update(events, Screen, Frame);
            World.Update(Frame);
            World.Draw([Camera], Screen);
        }

        /// <summary>The place on the screen that shows a place on a canvas.</summary>
        public Vector2 At(WorldCanvas canvas, Vector2 position) => Camera.WorldToScreenPoint(canvas.WorldPosition(position)!.Value, Screen).Position;

        public Vector2 At(WorldCanvas canvas, Widget widget) => At(canvas, widget.Bounds.Center);
    }

    private static readonly Vector3 Ahead = new(0, 0, -2);

    [Fact]
    public void TheCursorPressesAWidgetOnTheCanvas()
    {
        var game = new Game();
        var clicks = 0;
        var button = new Button("Open", () => clicks++) { HorizontalAlign = Align.Start, VerticalAlign = Align.End };
        var canvas = game.Add(Ahead, ui: button);
        var calls = new List<string>();
        canvas.PointerEntered += _ => calls.Add("in");
        canvas.PointerLeft += _ => calls.Add("out");
        canvas.Pressed += _ => calls.Add("press");
        game.Step();
        var at = game.At(canvas, button);
        Assert.True(at.X < Middle.X && at.Y > Middle.Y, "a widget at the bottom left is there on the screen too");

        game.Step(input => input.PointerMove(at));
        Assert.Same(canvas, game.World.Hovered);
        Assert.True(game.Gui.WantsPointer);
        game.Step(input => input.PointerDown(at));
        Assert.Equal(0, clicks);
        game.Step(input => input.PointerUp(at));
        Assert.Equal(1, clicks);
        game.Step(input => input.PointerMove(new(5, 5)));
        Assert.Null(game.World.Hovered);
        Assert.False(game.Gui.WantsPointer);
        Assert.Equal(["in", "press", "out"], calls);
    }

    [Fact]
    public void ACapturedCursorPointsWithTheMiddleOfTheScreen()
    {
        var game = new Game { Captured = true };
        var clicks = 0;
        game.Add(Ahead, ui: new Button("Open", () => clicks++));
        game.Step();
        game.Step(input => input.Click(new(3, 3)));
        Assert.Equal(1, clicks);
        game.Camera.Yaw = MathF.PI / 2;
        game.Step(input => input.Click(new(3, 3)));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void ReachAndWhatIsInBetweenKeepThePointerOff()
    {
        var game = new Game { Captured = true };
        var canvas = game.Add(Ahead, Plain with { Reach = 1.5f });
        game.Step();
        Assert.Null(game.World.Hovered);
        canvas.Settings = canvas.Settings with { Reach = 2.5f };
        game.Step();
        Assert.Same(canvas, game.World.Hovered);

        var wall = game.Wall(new(0, 0, -1), layer: 4);
        game.Step();
        Assert.Null(game.World.Hovered);
        canvas.Settings = canvas.Settings with { BlockedBy = ~4u };
        game.Step();
        Assert.Same(canvas, game.World.Hovered);
        canvas.Settings = canvas.Settings with { BlockedBy = uint.MaxValue };
        wall.Visible = false;
        game.Step();
        Assert.Same(canvas, game.World.Hovered);
        canvas.Settings = canvas.Settings with { Interactive = false };
        game.Step();
        Assert.Null(game.World.Hovered);
    }

    [Fact]
    public void TheNearestCanvasTakesThePointerAndTheScreenGoesFirst()
    {
        var game = new Game();
        var far = game.Add(Ahead);
        var near = game.Add(new(0, 0, -1), Plain with { Width = 0.2f, Height = 0.2f });
        game.Step(input => input.PointerMove(Middle));
        Assert.Same(near, game.World.Hovered);
        game.Step(input => input.PointerMove(Middle + new Vector2(120, 0)));
        Assert.Same(far, game.World.Hovered);

        var clicks = 0;
        var over = game.Gui.Root.Add(new Button("Over", () => clicks++));
        game.Step();
        game.Step(input => input.Click(Middle));
        Assert.Equal(1, clicks);
        Assert.Null(game.World.Hovered);
        game.Gui.Root.Remove(over);

        var dialog = new Dialog("Paused");
        game.Gui.ShowModal(dialog);
        game.Step(input => input.PointerMove(new(300, 300)));
        Assert.Null(game.World.Hovered);
        game.Gui.CloseModal(dialog);
        game.Step(input => input.PointerMove(Middle));
        Assert.Same(near, game.World.Hovered);
    }

    [Fact]
    public void ADragHoldsTheCanvasPastItsEdge()
    {
        var game = new Game();
        var slider = new Slider(0, 1, 0.5f);
        var canvas = game.Add(Ahead, ui: slider);
        var other = game.Add(new(1.2f, 0, -2));
        game.Step();
        var start = game.At(canvas, slider);
        game.Step(input => input.PointerMove(start).PointerDown(start));
        var beyond = game.At(other, new Vector2(150, 100));
        game.Step(input => input.PointerMove(beyond));
        Assert.Equal(1, slider.Value, 3);
        Assert.Same(canvas, game.World.Hovered);
        Assert.Null(other.Pointer);
        game.Step(input => input.PointerUp(beyond));
        game.Step();
        Assert.Same(other, game.World.Hovered);
        Assert.Null(canvas.Pointer);
    }

    [Fact]
    public void TheWheelScrollsTheCanvasUnderThePointer()
    {
        var game = new Game { Captured = true };
        var column = new Stack(Orientation.Vertical);
        for (var row = 0; row < 40; row++) column.Add(new Label($"Row {row}"));
        var view = new ScrollView();
        view.Add(column);
        game.Add(Ahead, ui: view);
        game.Step();
        game.Step();
        var top = column.Bounds.Y;
        game.Step(input => input.Wheel(-1));
        game.Step();
        Assert.True(column.Bounds.Y < top);
    }

    [Fact]
    public void AFieldTakesTextUntilAPressElsewhere()
    {
        var game = new Game();
        var field = new TextInput("") { VerticalAlign = Align.Center };
        var canvas = game.Add(Ahead, ui: field);
        game.Step();
        var at = game.At(canvas, field);
        game.Step(input => input.Click(at));
        Assert.True(game.Gui.WantsKeyboard);
        game.Step(input => input.Text("hello").Key(GuiKey.Backspace));
        Assert.Equal("hell", field.Text);
        game.Step(input => input.Click(new(5, 5)));
        Assert.False(game.Gui.WantsKeyboard);
        game.Step(input => input.Text("x"));
        Assert.Equal("hell", field.Text);
    }

    [Fact]
    public void ALockedCanvasIsWorkedWithKeysAndLeftWithCancel()
    {
        var game = new Game();
        var pressed = new List<string>();
        var column = new Stack(Orientation.Vertical);
        column.Add(new Button("One", () => pressed.Add("one")));
        column.Add(new Button("Two", () => pressed.Add("two")));
        var canvas = game.Add(Ahead, ui: column);
        var locks = 0;
        canvas.LockChanged += _ => locks++;
        game.Step();
        game.Step(input => input.Key(GuiKey.Accept));
        Assert.Empty(pressed);

        Assert.True(canvas.Lock());
        Assert.Same(canvas, game.World.Locked);
        Assert.True(game.Gui is { WantsKeyboard: true, WantsGamepad: true });
        game.Step();
        game.Step(input => input.Key(GuiKey.Accept));
        game.Step(input => input.Key(GuiKey.Down).Key(GuiKey.Accept));
        Assert.Equal(["one", "two"], pressed);

        game.Step(input => input.Key(GuiKey.Cancel));
        Assert.False(canvas.IsLocked);
        Assert.False(game.Gui.WantsGamepad);
        Assert.Equal(2, locks);
        game.Step(input => input.Key(GuiKey.Accept));
        Assert.Equal(2, pressed.Count);

        // Keys of the same frame come before the one that leaves, and leave no focus behind.
        canvas.Lock();
        game.Step();
        game.Step(input => input.Key(GuiKey.Down).Key(GuiKey.Accept).Key(GuiKey.Cancel));
        Assert.Equal(["one", "two", "two"], pressed);
        Assert.False(canvas.IsLocked);
        Assert.Null(canvas.Gui.Focused);
    }

    [Fact]
    public void OneCanvasIsLockedAtATimeAndAHiddenOneLetsGo()
    {
        var game = new Game();
        var (first, second) = (game.Add(Ahead), game.Add(new(1.5f, 0, -2), Plain with { LockOnPress = true }));
        game.Step();
        first.Lock();
        var at = game.At(second, new Vector2(100, 100));
        game.Step(input => input.Click(at));
        Assert.False(first.IsLocked);
        Assert.True(second.IsLocked);
        second.Node.Visible = false;
        game.Step();
        Assert.Null(game.World.Locked);
        Assert.False(second.Lock());
    }

    [Fact]
    public void AScriptPointsWithARayFromAnyNode()
    {
        var game = new Game();
        var clicks = 0;
        var canvas = game.Add(Ahead, ui: new Button("Open", () => clicks++));
        game.Step();
        var hand = new Ray(new(0.2f, 0.1f, -1.5f), new(0, 0, -3));
        Assert.Same(canvas, game.World.Point(hand));
        game.Step();
        Assert.NotNull(canvas.Pointer);
        Assert.Null(game.World.Hovered);
        Assert.Same(canvas, game.World.Point(hand, pressed: true));
        game.Step();
        game.World.Point(hand);
        game.Step();
        Assert.Equal(1, clicks);

        game.World.Point(hand, pressed: true);
        game.Step();
        game.Step();
        Assert.Null(canvas.Pointer);
        Assert.Null(game.World.Point(hand, reach: 0.4f));
        Assert.Null(game.World.Point(new(hand.Origin, Vector3.UnitZ)));
        Assert.Null(game.World.Point(new(new(0, 0, -3), Vector3.UnitZ)));
    }

    [Fact]
    public void AScriptedCursorReplacesTheMouse()
    {
        var game = new Game();
        var canvas = game.Add(Ahead);
        game.World.PointerPosition = game.At(canvas, new Vector2(50, 150));
        game.Step(input => input.PointerMove(new(5, 5)));
        Assert.Same(canvas, game.World.Hovered);
        Assert.True(Vector2.Distance(new(50, 150), canvas.Pointer!.Value) < 0.1f);
        game.World.PointerPosition = null;
        game.Step(input => input.PointerMove(new(5, 5)));
        Assert.Null(game.World.Hovered);
        game.World.PlayerPointer = false;
        game.Step(input => input.PointerMove(Middle));
        Assert.Null(game.World.Hovered);
    }

    [Fact]
    public void ACanvasIsDrawnOnlyWhenItChanges()
    {
        var game = new Game();
        var label = new Label("One");
        var canvas = game.Add(Ahead, ui: label);
        for (var frame = 0; frame < 5; frame++) game.Step();
        Assert.Equal(1, canvas.Redraws);
        label.Text = "Two";
        game.Step();
        game.Step();
        Assert.Equal(2, canvas.Redraws);
        canvas.Settings = canvas.Settings with { Background = Vector4.One };
        game.Step();
        Assert.Equal(3, canvas.Redraws);
        canvas.Refresh();
        game.Step();
        Assert.Equal(4, canvas.Redraws);
        Assert.Equal(4, game.Painter.Painted.Count);

        var image = new DynamicTexture(4, 4);
        canvas.Show(new Image { Texture = image });
        game.Step();
        game.Step();
        var before = canvas.Redraws;
        image.SetPixels(new(0, 0, 1, 1), [255, 0, 0, 255]);
        game.Step();
        game.Step();
        Assert.Equal(before + 1, canvas.Redraws);
    }

    [Fact]
    public void AFarOrUnseenCanvasKeepsItsPicture()
    {
        var game = new Game();
        var label = new Label("0");
        var canvas = game.Add(Ahead, Plain with { UpdateDistance = 5 }, label);
        game.Step();
        Assert.True(canvas.IsUpdating);
        Assert.Equal(1, canvas.Redraws);

        void Change(string text, long redraws)
        {
            label.Text = text;
            game.Step();
            game.Step();
            Assert.Equal(redraws, canvas.Redraws);
        }

        game.Camera.Yaw = MathF.PI;
        Change("behind", 1);
        Assert.False(canvas.IsUpdating);
        game.Camera.Yaw = 0;
        Change("ahead", 2);
        game.Camera.Position = new(0, 0, 10);
        Change("far", 2);
        canvas.Settings = canvas.Settings with { UpdateDistance = 0 };
        Change("no limit", 3);
        canvas.Node.Visible = false;
        Change("hidden", 3);
    }

    [Fact]
    public void ACurvedQuadKeepsItsSizeAndIsHitWhereItIsDrawn()
    {
        var flat = WorldCanvasQuad.Create(2, 1, 0);
        var curved = WorldCanvasQuad.Create(2, 1, 60);
        Assert.Equal(4, flat.Vertices.Count);
        var width = 0f;
        for (var index = 0; index + 2 < curved.Vertices.Count; index += 2)
            width += Vector3.Distance(curved.Vertices[index].Position, curved.Vertices[index + 2].Position);
        Assert.Equal(2, width, 2);
        Assert.True(curved.Vertices[0].Position.Z > 0, "the edges come towards the viewer");
        Assert.True(curved.Vertices[0].Normal.X > 0, "and turn to the middle");
        Assert.True(WorldCanvasQuad.Create(2, 1, -60).Vertices[0].Position.Z < 0);

        var game = new Game();
        foreach (var curvature in (float[])[0, 90, -90])
        {
            var canvas = game.Add(Ahead, Plain with { Curvature = curvature });
            var target = new Vector2(20, 160);
            var point = canvas.WorldPosition(target)!.Value;
            var position = canvas.PositionAt(new(Vector3.Zero, point));
            Assert.True(Vector2.Distance(target, position!.Value) < 1, $"{curvature}: {position}");
            canvas.Node.Visible = false;
        }
    }

    [Fact]
    public void AMeshShowsTheCanvasThroughItsUvs()
    {
        var game = new Game { Captured = true };
        var wall = game.Wall(Ahead, 1);
        wall.Transform.Scale = new(2, 1, 1);
        wall.Components = wall.Components! with { WorldCanvas = Plain with { Surface = WorldCanvasSurface.Mesh } };
        var canvas = game.World.Get(wall, game.Scene, null)!;
        game.Step();
        Assert.Same(canvas, game.World.Hovered);
        Assert.Equal(new(100, 100), canvas.Pointer);
        Assert.Equal(new(0.5f, 0, -2), canvas.WorldPosition(new(150, 100)));
        Assert.Null(canvas.Quad);
    }

    [Fact]
    public void SettingsAreCheckedAndSaved()
    {
        var scene = new Scene();
        Assert.Throws<ArgumentException>(() => scene.CreateWorldCanvas("Bad", default, new() { Width = 0 }));
        Assert.Throws<ArgumentException>(() => scene.CreateWorldCanvas("Bad", default, new() { PixelHeight = 9000 }));
        Assert.Throws<ArgumentException>(() => scene.CreateWorldCanvas("Bad", default, new() { Curvature = 360 }));
        var settings = Plain with { Curvature = 30, Shading = WorldCanvasShading.Lit, PressAction = "Use", LockOnPress = true };
        scene.CreateWorldCanvas("Good", Ahead, settings);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(settings, loaded.Root.Children.Single().Components!.WorldCanvas);
    }

    /// <summary>A door terminal, as a game would write one.</summary>
    private sealed class Terminal : Behaviour
    {
        public static Terminal? Running;
        public WorldCanvas Canvas = null!;
        public int Opened;

        public override void Start()
        {
            Running = this;
            Canvas = App.GetWorldCanvas(Scene.CreateWorldCanvas("Door", Ahead, Plain))!;
            Canvas.Show(new Button("Open", () => Opened++));
        }

        public override void Update(Time time)
        {
            // A tool that taps the button every other frame.
            if (Opened < 2) App.WorldUi.Point(new(Vector3.Zero, -Vector3.UnitZ), pressed: time.FrameCount % 2 == 0);
        }
    }

    [Fact]
    public void ABehaviourMakesUsesAndRemovesACanvas()
    {
        var scene = new Scene();
        scene.MainCamera.Position = Vector3.Zero;
        scene.MainCamera.Yaw = scene.MainCamera.Pitch = 0;
        scene.Root.Add(new Node("Script") { Behaviours = { typeof(Terminal).FullName! } });
        // An authored button joins the canvas of the node above it.
        var authored = scene.CreateWorldCanvas("Authored", new(0, 5, -2), Plain);
        authored.Add(new Node("Label") { Components = new() { Widget = new() { Kind = WidgetKind.Label, Text = "Hi" } } });
        authored.Add(new Node("Settings") { Components = new() { Widget = new() { Kind = WidgetKind.SettingsButton } } });
        using var runtime = new SceneRuntime(null!, scene, null,
            new() { Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-canvas-tests")))) }, isolatedWidgets: true, new ScriptAssembly([typeof(Terminal)]));
        var time = new Time { FixedStep = 1f / 60 };
        for (var frame = 0; frame < 20; frame++)
        {
            time.Advance(1.0 / 60);
            runtime.Update(time);
            time.CountFrame();
        }
        var script = Terminal.Running!;
        Assert.Equal(2, script.Opened);
        Assert.Equal(2, runtime.App.WorldUi.Canvases.Count);
        Assert.Contains(script.Canvas.Node, scene.Root.Children);

        var menu = runtime.App.GetWorldCanvas(authored)!;
        Assert.Equal(2, menu.Gui.Root.Children.Count);
        Assert.IsType<Label>(menu.Gui.Root.Children[0]);
        menu.SettingsMenu.Open();
        Assert.True(menu.SettingsMenu.IsOpen);
        Assert.False(runtime.App.SettingsMenu.IsOpen);
        Assert.Single(menu.Gui.Modals);

        script.Canvas.Lock();
        runtime.App.Destroy(script.Canvas.Node);
        time.Advance(1.0 / 60);
        runtime.Update(time);
        Assert.Null(runtime.App.WorldUi.Locked);
        Assert.Same(menu, Assert.Single(runtime.App.WorldUi.Canvases));
        authored.Components = authored.Components! with { WorldCanvas = null };
        Assert.Null(runtime.App.GetWorldCanvas(authored));
        Assert.Empty(runtime.App.WorldUi.Canvases);
    }

    [Fact]
    public void AFingerThatPressesOneCanvasAfterAnotherLeavesTheFirst()
    {
        var game = new Game();
        var (first, second) = (game.Add(new(-0.6f, 0, -2)), game.Add(new(0.6f, 0, -2)));
        var calls = new List<string>();
        first.PointerLeft += _ => calls.Add("first left");
        second.PointerEntered += _ => calls.Add("second entered");
        game.Step();
        var (left, right) = (game.At(first, new Vector2(100)), game.At(second, new Vector2(100)));
        // A touch screen tells of a place only when a finger is there.
        game.Step(input => input.PointerDown(left).PointerUp(left).PointerDown(right).PointerUp(right));
        Assert.Null(first.Pointer);
        Assert.Same(second, game.World.Hovered);
        Assert.Equal(["first left", "second entered"], calls);
    }

    [Fact]
    public void AFingerDragsAPageOnACanvas()
    {
        var game = new Game();
        var column = new Stack(Orientation.Vertical);
        for (var row = 0; row < 40; row++) column.Add(new Label($"Row {row}"));
        var view = new ScrollView();
        view.Add(column);
        var canvas = game.Add(Ahead, ui: view);
        game.Step();
        game.Step();
        Assert.Equal(0, Drag());
        game.Gui.PointerIsFinger = true;
        Assert.InRange(Drag(), 40, 100);

        float Drag()
        {
            var top = column.Bounds.Y;
            var (from, to) = (game.At(canvas, new Vector2(100, 160)), game.At(canvas, new Vector2(100, 80)));
            game.Step(input => input.PointerMove(from).PointerDown(from));
            game.Step(input => input.PointerMove(Vector2.Lerp(from, to, 0.5f)));
            game.Step(input => input.PointerMove(to));
            game.Step(input => input.PointerUp(to));
            game.Step();
            return top - column.Bounds.Y;
        }
    }

    [Fact]
    public void ACharacterInFrontOfAScreenBlocksItWhereItsPoseIs()
    {
        var game = new Game();
        var model = RagdollHumanoid.Create(Vector4.One);
        var root = ModelHierarchy.CreateHierarchy(model, "mannequin.glb");
        var canvas = game.Add(Ahead);
        game.Scene.Root.Add(root);
        foreach (var (part, primitive) in Scene.AuthoredNodes(root).Where(node => node.MeshRenderer is not null).Zip(model.Meshes[0].Primitives))
        {
            var data = primitive.Data;
            var mesh = part.MeshRenderer!.Mesh = Mesh.CreateHosted(data.Vertices.ToArray(), data.Indices.ToArray(), MeshUsage.Static);
            mesh.Source!.SkinWeights.AddRange(data.SkinWeights);
            mesh.SkinBounds = new(SkinSourceVertex.Pack(data.Vertices.ToArray(), data.SkinWeights.ToArray()));
        }
        var instance = ModelInstance.Bind(model, root);
        instance.Sample(null, 0);
        // From the side, a shin of the standing character is in the middle.
        root.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var shin = Vector3.Transform(new(0, -0.3f, 0), root.Find("LowerLeg.L")!.WorldMatrix);
        root.Transform.Position = new Vector3(0, 0, -1) - shin;
        game.Step(input => input.PointerMove(Middle));
        Assert.Null(game.World.Hovered);

        // In the middle of a step both legs are elsewhere, though the mesh at rest would still hide the screen.
        instance.Sample(instance.Clips[1], 12 / 60f);
        game.Step(input => input.PointerMove(Middle));
        Assert.Same(canvas, game.World.Hovered);
    }

    [Fact]
    public void CanvasesAreFoundWithoutLookingThroughTheSceneInEveryFrame()
    {
        var game = new Game();
        for (var index = 0; index < 2000; index++) game.Scene.Root.Add(new Node("Rock"));
        var canvas = game.Add(Ahead);
        for (var frame = 0; frame < 5; frame++) game.World.CanvasAt(new(Vector3.Zero, -Vector3.UnitZ), out _);
        var list = game.World.Canvases;
        Assert.Same(canvas, Assert.Single(list));
        Assert.Same(list, game.World.Canvases);
        canvas.Node.Visible = false;
        game.Step();
        Assert.Empty(game.World.Canvases);
        canvas.Node.Visible = true;
        var second = game.Add(new(1, 0, -2));
        game.Step();
        Assert.Equal([canvas, second], game.World.Canvases);
    }

    [Fact]
    public void ACanvasThatItsOwnGuiRemovesIsNotDrawn()
    {
        var game = new Game();
        WorldCanvas canvas = null!;
        var button = new Button("Close", () =>
            canvas.Node.Components = canvas.Node.Components! with { WorldCanvas = null });
        canvas = game.Add(Ahead, ui: button);
        game.Step();
        var painted = game.Painter.Painted.Count;
        var at = game.At(canvas, button);
        game.Step(input => input.PointerMove(at).PointerDown(at).PointerUp(at));
        game.Step();
        Assert.Equal(painted, game.Painter.Painted.Count);
        Assert.Null(game.World.Hovered);
    }

    [Fact]
    public void TheNextGameStartsWithThePlayersOwnPointer()
    {
        var game = new Game();
        game.World.PlayerPointer = false;
        game.World.PointerPosition = Middle;
        game.World.Add(new Scene(), null);
        Assert.False(game.World.PlayerPointer);
        game.World.Add(new Scene(), null, main: true);
        Assert.Equal((true, null), (game.World.PlayerPointer, game.World.PointerPosition));
    }
}
