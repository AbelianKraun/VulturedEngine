using Vultured.Ui;

namespace Vultured;

public abstract partial class Application
{
    /// <summary>Frames between two that a replay shows while it runs ahead.</summary>
    private const int SkippedFrames = 30;

    /// <summary>Records and replays the game this application runs, once a host has set <see cref="PlaySession.Stage"/>.</summary>
    internal PlaySession Session { get; } = new();

    /// <summary>The GUI's devices during a session and after it, until the game ends.</summary>
    private SilkGuiInput? _sessionGui;
    /// <summary>What a session with another step gives back when the game starts over.</summary>
    private float? _ownStep;
    private bool _stepped;
    /// <summary>The frames of the games before the last start over, which the clock forgot.</summary>
    private long _earlierFrames;
    private (int Width, int Height) _fitted;
    /// <summary>The window of the player while a replay has it at the size of the recording.</summary>
    private WindowRequest? _ownWindow;
    private long FramesRun => _earlierFrames + Time.FrameCount;

    /// <summary>The frames of the application are those of the game. The editor has frames of its own.</summary>
    internal virtual bool SessionFollowsFrames => true;

    private SessionBlocks LiveBlocks()
    {
        var blocks = SessionBlocks.None;
        if (GuiPointerBlocked) blocks |= SessionBlocks.GuiPointer;
        if (GuiKeyboardBlocked) blocks |= SessionBlocks.GuiKeyboard;
        if (GuiGamepadBlocked) blocks |= SessionBlocks.GuiGamepad;
        if (InputKeyboardBlocked) blocks |= SessionBlocks.ActionKeyboard;
        if (InputPointerBlocked) blocks |= SessionBlocks.ActionPointer;
        if (_debugUi?.WantsKeyboard == true) blocks |= SessionBlocks.DebugKeyboard;
        return blocks;
    }

    /// <summary>Begins the frame of the running session. Null at the end of a replay.</summary>
    internal double? AdvanceSession(double delta, int width, int height) => Session.BeginFrame(GameTime.FixedStep ?? delta, LiveBlocks(), width, height);

    private double BeginSessionFrame(double delta)
    {
        if (!SessionFollowsFrames || Session.Stage is null) return delta;
        Session.Prepare();
        GiveBack();
        var size = Window.Size;
        if (AdvanceSession(delta, size.X, size.Y) is { } recorded) return recorded;
        GiveBack();
        return delta;
    }

    /// <summary>Gives the player the step and the window from before a session that is over, whoever ended it.</summary>
    private void GiveBack()
    {
        if (Session.Tape is SessionReader) return;
        if (_ownWindow is { } window)
        {
            _desktopWindow.Request = window;
            (_ownWindow, _fitted) = (null, default);
        }
        if (Session.Tape is not null || !_stepped) return;
        (Time.FixedStep, _stepped) = (_ownStep, false);
    }

    /// <summary>Gives the interface the size it had in the recording, whatever the window has.</summary>
    private void FitCanvasToSession()
    {
        if (!SessionFollowsFrames || Session.Tape is not SessionReader tape) return;
        Canvas.SetFrameSize(new System.Numerics.Vector2(tape.Width, tape.Height) * Canvas.Scale);
        // The picture follows when it can. Nothing in the game depends on it.
        if (_fitted == (tape.Width, tape.Height)) return;
        _fitted = (tape.Width, tape.Height);
        _ownWindow ??= _desktopWindow.Request;
        _desktopWindow.Request = _desktopWindow.Request with { Mode = WindowMode.Windowed, Resolution = new(tape.Width, tape.Height) };
    }

    /// <summary>A replay on its way to the moment the viewer asked for shows only some of its frames.</summary>
    private bool SkipsDrawing => Session.Skipping && Session.Frame % SkippedFrames != 0;

    private void CountFrame(bool presented)
    {
        if (SessionFollowsFrames && Session.Tape is not null) presented = !Session.Decide(SessionDecision.NotPresented, !presented);
        if (!presented) return;
        Time.CountFrame();
        if (FramesRun == _options.FrameLimit) OnFrameLimit();
    }

    /// <summary>The state of a new game for the engine around it: the devices of the session, the clock and the GUI.</summary>
    internal void EnterSession()
    {
        _sessionGui = Session.Input is { } input ? new SilkGuiInput(input) : null;
        Gui.Clipboard = _sessionGui ?? _guiDevices;
        Gui.Restart();
        _guiInput.Clear();
        if (!SessionFollowsFrames) return;
        if (!_stepped) (_ownStep, _stepped) = (Time.FixedStep, true);
        Time.FixedStep = Session.Tape is { } tape ? tape.Start.FixedStep : _ownStep;
        _earlierFrames += Time.FrameCount;
        Time.Restart();
        (_previousSimulationTime, Renderer.SimulatedSeconds) = (0, 0);
    }

    /// <summary>The game ended, and the next one reads the real devices.</summary>
    internal void LeaveSession()
    {
        Session.Leave();
        _sessionGui = null;
        Gui.Clipboard = _guiDevices;
    }
}
