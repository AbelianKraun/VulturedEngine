using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

// The first-person walker of the terrain scene: C swaps the free camera for a PhysX character (WASD, Shift to run,
// Space to jump, right mouse drag to look). --walk-test scripts a few seconds of walking and jumping instead of a
// human and logs where the character is relative to the ground, for checking that it never falls through.
internal partial class TerrainScene
{
    private const float EyeHeight = 1.62f;
    private const float WalkSpeed = 5f;
    private const float RunSpeed = 12f;
    private const float WalkTestSeconds = 12f;

    /// <summary>What the player asks of the walker this frame, whatever device it came from.</summary>
    private readonly record struct WalkInput(Vector2 Move, bool Jump, bool Run);

    private CharacterController? _walker;
    private bool _walking;
    private bool _toggleWalkRequested;
    private double _walkTestStart = -1;
    private double _walkTestLog;
    private float _walkTestWorst = float.MaxValue;
    private int _walkTestJumps;
    private bool _walkTestSphereDropped;
    private PhysicsBody? _walkTestSphere;
    private bool _walkTestDone;

    private Vector3 GroundBelow(Vector3 position) => new(position.X, _field.GetHeight(position.X, position.Z) + 0.1f, position.Z);

    private void UpdateWalking()
    {
        if (Options.WalkTest && _walkTestStart < 0)
        {
            _walkTestStart = Time.Total;
            Scene.MainCamera.Pitch = -0.15f;
            SetWalking(true);
        }
        if (_toggleWalkRequested)
        {
            _toggleWalkRequested = false;
            SetWalking(!_walking);
        }
        if (_walking) Walk(Options.WalkTest ? ScriptedWalkInput() : ReadWalkInput());
    }

    private void SetWalking(bool walking)
    {
        _walking = walking;
        // The capsule exists only while walking, so it never blocks thrown spheres as an invisible post.
        if (walking) _walker = _physics!.World.CreateCharacter(new CharacterOptions(), GroundBelow(Scene.MainCamera.Position));
        else { _walker?.Destroy(); _walker = null; }
        Log.Info(walking ? "Camera: walking" : "Camera: free");
    }

    private WalkInput ReadWalkInput()
    {
        var keyboard = App.Ui.WantsKeyboard || App.Gui.WantsKeyboard ? null : App.Input.Keyboards.FirstOrDefault();
        var gamepad = App.Ui.WantsGamepad ? null : GamepadActions.FirstConnected(App.Input);
        var actions = gamepad is null ? default : GamepadActions.Read(gamepad);
        var move = actions.Move;
        if (keyboard?.IsKeyPressed(Key.W) == true) move.Y += 1;
        if (keyboard?.IsKeyPressed(Key.S) == true) move.Y -= 1;
        if (keyboard?.IsKeyPressed(Key.D) == true) move.X += 1;
        if (keyboard?.IsKeyPressed(Key.A) == true) move.X -= 1;
        var jump = keyboard?.IsKeyPressed(Key.Space) == true
            || gamepad?.Buttons.Any(b => b.Name == ButtonName.A && b.Pressed) == true;
        return new WalkInput(move, jump, actions.Fast || keyboard?.IsKeyPressed(Key.ShiftLeft) == true);
    }

    private void Walk(WalkInput input)
    {
        var camera = Scene.MainCamera;
        var forward = Vector3.Normalize(new Vector3(camera.Forward.X, 0, camera.Forward.Z));
        var right = Vector3.Normalize(new Vector3(camera.Right.X, 0, camera.Right.Z));
        var wish = forward * input.Move.Y + right * input.Move.X;
        if (wish.LengthSquared() > 1f) wish = Vector3.Normalize(wish);
        if (input.Jump) _walker!.Jump();
        _walker!.Move(wish * (input.Run ? RunSpeed : WalkSpeed), Time.Delta);
        camera.Position = _walker.FootPosition + new Vector3(0, EyeHeight, 0);
    }

    // --- Scripted walk (--walk-test) -------------------------------------------------------------
    // 0-1.5 s fall to the ground, 1.5-5 s walk forward jumping at 3 and 4 s, 5-6 s turn right,
    // 6-9 s walk on, a sphere is dropped on the ground ahead at 6 s, 9-12 s run, then the verdict.

    private WalkInput ScriptedWalkInput()
    {
        var t = (float)(Time.Total - _walkTestStart);
        if (t > 5f && t < 6f) Scene.MainCamera.Yaw += Time.Delta * (MathF.PI / 2);
        if (t > 6f && !_walkTestSphereDropped)
        {
            _walkTestSphereDropped = true;
            var p = Scene.MainCamera.Position + Vector3.Normalize(new Vector3(Scene.MainCamera.Forward.X, 0, Scene.MainCamera.Forward.Z)) * 4f;
            _walkTestSphere = _physics!.SpawnSphere(new Vector3(p.X, _field.GetHeight(p.X, p.Z) + 1.5f, p.Z), Vector3.Zero);
        }
        var jump = (t > 3f && t < 3.1f) || (t > 4f && t < 4.1f);
        if (jump) _walkTestJumps++;
        var move = t switch
        {
            < 1.5f => Vector2.Zero,
            < 5f => Vector2.UnitY,
            < 6f => Vector2.Zero,
            _ => Vector2.UnitY,
        };
        return new WalkInput(move, jump, Run: t > 9f);
    }

    private void LogWalkTest()
    {
        if (_walkTestDone || _walker is null) return;
        var foot = _walker.FootPosition;
        var clearance = foot.Y - _field.GetHeight(foot.X, foot.Z);
        var t = (float)(Time.Total - _walkTestStart);
        if (t > 1.5f) _walkTestWorst = MathF.Min(_walkTestWorst, clearance);

        if (Time.Total - _walkTestLog >= 0.5)
        {
            _walkTestLog = Time.Total;
            var ball = _walkTestSphere is { IsDestroyed: false } b
                ? FormattableString.Invariant($", ball ({b.Position.X:F1}, {b.Position.Y:F2}, {b.Position.Z:F1}) clearance {b.Position.Y - _field.GetHeight(b.Position.X, b.Position.Z):F2}")
                : "";
            Log.Info(FormattableString.Invariant(
                $"walk-test t={t:F1}: foot ({foot.X:F1}, {foot.Y:F2}, {foot.Z:F1}) ground {_field.GetHeight(foot.X, foot.Z):F2} clearance {clearance:F3} grounded {_walker.IsGrounded} vy {_walker.VerticalSpeed:F1}{ball}"));
        }

        if (t < WalkTestSeconds) return;
        _walkTestDone = true;
        var ballOk = _walkTestSphere is null || _walkTestSphere.Position.Y > _field.GetHeight(_walkTestSphere.Position.X, _walkTestSphere.Position.Z) - 0.05f;
        var pass = _walkTestWorst > -0.05f && ballOk && _walker.IsGrounded;
        Log.Info(FormattableString.Invariant(
            $"walk-test {(pass ? "PASS" : "FAIL")}: lowest foot clearance {_walkTestWorst:F3} m, ball above ground {ballOk}, grounded at end {_walker.IsGrounded}, {_walkTestJumps} jump frames"));
    }
}
