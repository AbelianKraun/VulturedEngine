using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;

namespace Vultured;

/// <summary>
/// The photo mode of the game, as <c>App.PhotoMode</c>. It stops or slows the game, frees the camera, changes the look of
/// the picture and saves it. A node with a Photo mode component, or one call of <see cref="Enable"/>, gives it to the
/// player; a script can also open it, move <see cref="Camera"/>, set <see cref="Look"/> and take the picture itself.
/// A game adds and removes rows through <see cref="Section"/> and restyles the panel through <see cref="Gui.Theme"/> and
/// <see cref="Built"/>. It belongs to the active scene and closes when that scene ends.
/// </summary>
public sealed partial class PhotoMode
{
    private const float PoseStep = 1f / 30, FarFocus = 1000;
    private readonly Gui? _gui;
    private readonly Captures _captures;
    private readonly InputActions _input;
    private readonly ScriptEvent<bool> _openChanged = new();
    private AppServices? _app;
    private (AppServices From, PhotoModeSettings Settings)? _component;
    private (float Before, float During) _scale;
    private Node? _subject;
    private bool _keyWasDown;
    private readonly bool _browser;
    private const string NoFocus = "The browser draws no depth of field.";

    /// <param name="gui">Where its panel shows; null for a host without one, where only scripts work it.</param>
    /// <param name="browser">The browser draws no depth of field, so its rows only say so.</param>
    internal PhotoMode(Gui? gui, Captures captures, InputActions input, bool browser = false)
    {
        (_gui, _captures, _input, _browser) = (gui, captures, input, browser);
        if (browser) Text = new()
        {
            KeyboardHelp = "Drag to look, W A S D and Q E to move, Shift for speed, wheel to zoom. H hides this panel, P takes the picture.",
            TouchHelp = "Drag to look.",
        };
        AddOwnSections();
    }

    /// <summary>What the player may do. The component of the scene sets it when there is one.</summary>
    public PhotoModeSettings Settings { get; private set; } = new();

    /// <summary>The player can open it with <see cref="PhotoModeSettings.OpenKey"/> and <see cref="PhotoModeSettings.OpenAction"/>.</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>Gives the photo mode to the player, for this scene and the next ones, without a component.</summary>
    /// <exception cref="ArgumentException">A setting is out of range.</exception>
    public void Enable(PhotoModeSettings? settings = null)
    {
        settings ??= new();
        settings.Validate();
        (Settings, IsEnabled) = (settings, true);
    }

    /// <summary>Takes it away from the player and closes it. Scripts can still <see cref="Open"/> it.</summary>
    public void Disable()
    {
        IsEnabled = false;
        Close();
    }

    /// <summary>The colour filters the player can choose. Add, change or remove them before it opens.</summary>
    public IList<PhotoFilter> Filters { get; } = [.. PhotoFilter.Defaults];

    public bool IsOpen { get; private set; }

    /// <summary>It opened (true) or closed (false). A handler that a behaviour adds goes away with it.</summary>
    public event Action<bool> OpenChanged { add => _openChanged.Add(value); remove => _openChanged.Remove(value); }

    /// <summary>The camera, while it is open.</summary>
    public PhotoCamera Camera { get; } = new();

    /// <summary>The look of the picture. It starts as the game's own each time the photo mode opens. Assign a changed copy.</summary>
    /// <exception cref="ArgumentException">A value is out of range, or there is no filter of that name.</exception>
    public PhotoLook Look
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            if (value.Filter is { } name && Filter(name) is null) throw new ArgumentException($"The photo mode has no filter '{name}'.", nameof(value));
            field = value;
        }
    } = new();

    /// <summary>The size of the pictures the player takes. The frame comes from <see cref="Look"/> and the folder from <see cref="Settings"/>.</summary>
    public PictureSettings Picture
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            field = value;
        }
    } = new();

    /// <summary>Leaves the subject out of the picture.</summary>
    public bool HideSubject { get; set; }

    /// <summary>Opens it, whether or not it is enabled for the player.</summary>
    /// <exception cref="InvalidOperationException">No scene is running.</exception>
    public void Open()
    {
        if (IsOpen) return;
        var app = _app ?? throw new InvalidOperationException("The photo mode needs a running scene.");
        var main = app.LoadedScene.MainCamera;
        _subject = Settings.SubjectNode is { } id && Guid.TryParse(id, out var guid) ? Find(app.LoadedScene.Root, guid) : null;
        var pose = CameraPose.Of(main);
        Camera.Clearance = app.Clearance;
        Camera.Begin(pose, Settings, _subject, MathF.Min(Ahead(app, new(pose.Position, pose.Forward)) ?? 3, Settings.MaxDistance));

        var post = app.GetBlendedPost().PostProcessing;
        _start = Look = new()
        {
            Vignette = post.Vignette, DepthOfField = post.DepthOfField, Aperture = Math.Clamp(post.Aperture, 0.7f, 64),
            FocusDistance = Math.Clamp(post.Autofocus ? Ahead(app, new(pose.Position, pose.Forward)) ?? post.FocusDistance : post.FocusDistance, 0.1f, 100000),
            Frame = Look.Frame,
        };
        HideSubject = false;
        _scale = (app.Time.Scale, Settings.TimeScale);
        app.Time.Scale = Settings.TimeScale;
        IsOpen = true;
        ShowPanel();
        _openChanged.Raise(true);
    }

    /// <summary>Gives the camera and the time back to the game.</summary>
    public void Close()
    {
        if (!IsOpen) return;
        // They show what the photo mode does, or nothing.
        _captures.TakeWaiting(all: true);
        IsOpen = false;
        HidePanel();
        if (_app is { } app)
        {
            app.LoadedScene.Rendering.Photo = null;
            // A script that changed the time meanwhile has the last word.
            if (app.Time.Scale == _scale.During) app.Time.Scale = _scale.Before;
        }
        _subject = null;
        _openChanged.Raise(false);
    }

    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    /// <summary>Saves what the camera sees, without the panel. The file is also told by <see cref="Captures.PictureSaved"/>.</summary>
    /// <remarks>While the photo mode is open the picture waits up to five seconds for the textures it shows, at its own size.</remarks>
    /// <returns>As <see cref="Captures.TakePicture(PictureSettings)"/>.</returns>
    public Task<CaptureResult> TakePicture()
    {
        var picture = Picture with { IncludeHud = false, Frame = Look.Frame, Folder = Settings.Folder };
        if (!IsOpen || _app?.Textures is not { Available: true } textures) return _captures.TakePicture(picture);
        textures.PictureScale = MathF.Max(1, _captures.HeightOf(picture));
        var saved = _captures.TakePicture(picture, textures.Synchronous ? Task.CompletedTask : textures.WaitUntilSharp());
        _ = saved.ContinueWith(_ => textures.PictureScale = 1, TaskScheduler.Default);
        return saved;
    }

    /// <summary>
    /// Focuses on what is at a point of the picture, from 0,0 at the top-left to 1,1, and turns depth of field on. Where
    /// there is nothing it focuses far away.
    /// </summary>
    /// <returns>The distance in metres.</returns>
    public float FocusAt(Vector2 point)
    {
        if (!IsOpen || _app is not { } app) throw new InvalidOperationException("Open the photo mode first.");
        var pose = Camera.Pose;
        var half = new Vector2(app.PictureSize.X / MathF.Max(1e-3f, app.PictureSize.Y), 1) * (Camera.IsOrthographic ? pose.OrthographicSize : MathF.Tan(pose.FieldOfView / 2));
        var across = new Vector3((point.X - 0.5f) * 2 * half.X, (0.5f - point.Y) * 2 * half.Y, 0);
        var (origin, way) = Camera.IsOrthographic
            ? (pose.Position + Vector3.Transform(across, pose.Rotation), pose.Forward)
            : (pose.Position, Vector3.Normalize(Vector3.Transform(across - Vector3.UnitZ, pose.Rotation)));
        // The lens focuses on a plane, so the depth along the view counts.
        var depth = Ahead(app, new(origin, way)) is { } distance ? distance * Vector3.Dot(way, pose.Forward) : FarFocus;
        Look = Look with { DepthOfField = true, FocusDistance = Math.Clamp(depth, 0.1f, FarFocus) };
        return Look.FocusDistance;
    }

    /// <summary>Moves the subject's animation on by a thirtieth of a second, or every animation when there is no subject.</summary>
    public void StepPose()
    {
        if (_app is not { } app) return;
        foreach (var (node, animator) in app.Animators.ToArray())
            if (_subject is null || Within(node, _subject)) animator.Advance(PoseStep);
    }

    private static bool Within(Node node, Node root)
    {
        for (var at = node; at is not null; at = at.Parent)
            if (at == root) return true;
        return false;
    }

    private static Node? Find(Node node, Guid id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
            if (Find(child, id) is { } found) return found;
        return null;
    }

    private PhotoFilter? Filter(string name) => Filters.FirstOrDefault(filter => filter.Name == name);

    /// <summary>Metres to the first surface along a ray: a mesh, or a collider where there is no mesh to ask.</summary>
    private static float? Ahead(AppServices app, Ray ray)
    {
        var best = SceneQueries.RaycastWith(app.LoadedScene.Root, static node => SceneQueries.MeshGeometry(node) is { Source: not null } shown ? shown : null, ray, out var hit, FarFocus, RaycastPrecision.Triangles, cullBackFaces: false)
            ? hit.Distance : FarFocus;
        if (app.Clearance is { } clearance) best = MathF.Min(best, clearance(ray.Origin, ray.Direction, best, 0.01f, uint.MaxValue, null));
        return best < FarFocus ? best : null;
    }

    // The runtime

    /// <summary>The active scene starts: the photo mode works on it from now on.</summary>
    internal void Attach(AppServices app)
    {
        Close();
        // The component of the scene before has had its time; Enable by a script holds on.
        if (_component is not null) (_component, IsEnabled) = (null, false);
        _app = app;
        _captures.ResolveLogo = key => app.LoadedScene.ResolveSceneTexture?.Invoke(key, false);
    }

    /// <summary>A scene ends.</summary>
    internal void Detach(AppServices app)
    {
        if (_component?.From == app) Follow(app, null);
        if (_app != app) return;
        Close();
        _app = null;
        _captures.ResolveLogo = null;
    }

    /// <summary>Follows the component of a loaded scene, whichever comes first.</summary>
    private void Follow(AppServices app, PhotoModeSettings? settings)
    {
        if (settings is null)
        {
            if (_component?.From != app) return;
            _component = null;
            Disable();
        }
        else if (_component is null || _component.Value.From == app && !ReferenceEquals(_component.Value.Settings, settings))
        {
            _component = (app, settings);
            try { Enable(settings); }
            catch (ArgumentException error)
            {
                Log.Write(LogLevel.Warning, error.Message, new(LogTopic.Game));
                Disable();
            }
        }
    }

    /// <summary>After a scene's cameras found their places, puts this one in the main camera's.</summary>
    internal void Update(AppServices app, Time time, PhotoModeSettings? component)
    {
        Follow(app, component);
        if (app != _app) return;
        if (IsEnabled && !Typing) ReadOpenKeys(app);
        if (!IsOpen) return;

        // A picture takes a few frames, in which nothing may move.
        _captures.TakeWaiting();
        if (!_captures.TakingPicture) ReadControls(app, time.UnscaledDelta);
        Camera.Follow();
        app.LoadedScene.Cameras.ShowPhoto(app.LoadedScene.MainCamera, Camera.Pose, HideSubject ? _subject : null);
        app.LoadedScene.Rendering.Photo = new(Look, Look.Filter is { } name ? Filter(name) : null, Camera.Position);
        UpdatePanel();
    }

    /// <summary>The keys belong to a text field, a menu or a dialog of the game.</summary>
    private bool Typing => IsOpen ? !HasKeys : _gui?.WantsKeyboard == true;

    private void ReadOpenKeys(AppServices app)
    {
        var down = Settings.OpenKey != Key.Unknown && app.InputBindings.IsDown(Settings.OpenKey);
        var pressed = down && !_keyWasDown;
        _keyWasDown = down;
        // While it is open its own panel holds the actions back.
        if (pressed || !IsOpen && Settings.OpenAction is { } action && _input.Find(action)?.Pressed == true) Toggle();
    }
}
