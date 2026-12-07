using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class WebQueriesScene : DemoScene
{
    private SceneRuntime _runtime = null!;
    private WebCharacter _controller = null!;
    private WebPhysics _queries = null!;

    public override string Name => "web-queries";
    public override string Description => "Raycast, overlap e movimento cinematico con le query CPU del player web.";

    protected override void OnLoad()
    {
        _runtime = Own(new SceneRuntime(App, Scene));
        PlaceCamera(new(3.5f, 3.1f, 5.2f), new(0, 0.6f, 0));
        var ground = AddGround(new(0.23f, 0.30f, 0.32f, 1));
        ground.Components = ground.Components! with { Body = new() { BoxSize = new(20, 1, 20), Offset = new(0, -0.5f, 0) } };
        var cube = Add("Triangle mesh", Shared.Cube, Paint(new(0.82f, 0.32f, 0.07f, 1)),
            new(0, 0.6f, 0), new(1.2f));
        cube.Components = cube.Components! with { MeshRenderer = new() { Mesh = "query-cube" } };
        cube.Components = cube.Components! with { Body = new() { Shape = BodyShape.TriangleMesh } };
        var sphere = Add("Sphere collider", Shared.Sphere, Paint(new(0.13f, 0.62f, 0.38f, 1)), new(-2, 0.6f, -0.3f), new(1.2f));
        sphere.Components = sphere.Components! with { Body = new() { Shape = BodyShape.Sphere } };
        var player = Scene.Root.Add(new Node("Character") { Components = new() { Character = new() } });
        player.Transform.Position = new(1.9f, 0, 0.3f);
        var avatar = Add("Character mesh", Shared.Sphere, Paint(new(0.07f, 0.34f, 0.83f, 1)),
            new(0, 0.7f, 0), new(0.65f, 1.4f, 0.65f));
        player.Add(avatar);

        var mesh = MeshData.Cube();
        _queries = new WebPhysics(() => [Scene], key => key == "query-cube" ? mesh : null);
        _controller = new WebCharacter(player, _queries);
        _runtime.App.AddBehaviour<QueryMovement>(player).Controller = _controller;
    }

    public override void Update(float deltaSeconds)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _runtime.Update(Time);
        var label = "Move the pointer";
        if (TryPointerRay(out var ray) && _queries.Raycast(ray, 20) is { } hit)
        {
            DebugDraw.Point(hit.Point, 0.12f, new(1, 0.87f, 0.34f, 1));
            DebugDraw.Line(hit.Point, hit.Point + hit.Normal * 0.5f, new(0.3f, 1, 0.6f, 1));
            DebugDraw.Sphere(hit.Point, 0.45f, new(0.3f, 1, 0.6f, 1));
            var count = _queries.OverlapSphere(hit.Point, 0.45f).Count;
            label = $"{hit.Node.Name}    {count} overlap";
        }
        Renderer.Timings.Lap("Web CPU queries", start);
        DrawHint($"Arrows  move    Space  jump     |     {label}");
    }

    public override void DrawStats()
    {
        if (ImGuiNET.ImGui.CollapsingHeader("Web CPU queries"))
            ImGuiNET.ImGui.TextUnformatted(_controller.Grounded ? "Grounded" : "In air");
    }

    private sealed class QueryMovement : Behaviour
    {
        public WebCharacter Controller { get; set; } = null!;

        public override void Update(Time time)
        {
            var keyboard = Input.Keyboards[0];
            float Down(Key key) => keyboard.IsKeyPressed(key) ? 1 : 0;
            var velocity = new Vector3(Down(Key.Right) - Down(Key.Left), 0, Down(Key.Down) - Down(Key.Up));
            Controller.Move(velocity * 2.5f, time.Delta, keyboard.IsKeyPressed(Key.Space));
        }
    }
}
