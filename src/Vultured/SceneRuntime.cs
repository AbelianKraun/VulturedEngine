using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;
using Vultured.Splines;
using Vultured.Ui;
using Silk.NET.Input;

namespace Vultured;

/// <summary>Runs a scene's authored components and C# behaviours within an Vultured application.</summary>
public sealed partial class SceneRuntime : IDisposable
{
    private readonly Dictionary<string, SoundBuffer> _sounds = new(StringComparer.Ordinal);
    private readonly AudioDevice _audioDevice;
    private readonly SceneAudio _audio;
    private readonly AuthoredEmitters _particles = new();
    private readonly AuthoredTrails _trails = new();
    private readonly List<(Node Node, VolumetricFlame Flame, float Intensity, float Light)> _flames = [];
    private readonly List<(Node Node, PhysicsBody Body, BodyMotion Motion)> _bodies = [];
    private readonly List<(Node Node, CharacterController Controller, CharacterSettings Settings)> _characters = [];
    private readonly Dictionary<Node, Animator> _animators = [];
    private double _lastAnimationTime;
    private readonly Dictionary<Node, (Model Model, Ragdoll Rig, AnimationClip Clip)> _ragdolls = [];
    private readonly List<(Node Node, Node Path, SplineFollower Follower, PathFollowerSettings Settings, Vector3 OriginalScale)> _followers = [];
    private readonly List<IDisposable> _scriptResources = [];
    private readonly List<(Node Owner, Node Instance)> _ownedModels = [];
    private readonly Dictionary<string, ImportedModel> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture> _resolvedTextures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture> _resolvedDecalNormals = new(StringComparer.Ordinal);
    private readonly Func<string, bool, Texture?>? _sceneTextureResolver;
    private readonly Func<string, Tileset?>? _tilesetResolver;
    private readonly Func<string, SurfaceType?>? _surfaceResolver;
    private readonly Func<string, WeatherProfile?>? _weatherResolver;
    private readonly Func<string, AnimatorController?>? _controllerResolver;
    private readonly Func<string, SpriteRigAsset?>? _spriteRigResolver;
    private readonly Func<string, FractureData?>? _fractureResolver;
    private readonly Func<string, LightProfile?>? _profileResolver;
    private readonly Func<string, Texture?>? _linearTextureResolver;
    private readonly Application _application;
    private readonly AppServices _services;
    private readonly Dictionary<Node, VideoPlayer> _videos = [];
    private readonly Widget[] _previousWidgets;
    private readonly Theme _previousTheme;
    private readonly Terrain? _previousTerrain;
    private readonly Scene _scene;
    private readonly bool _isolatedWidgets;
    private PhysicsWorld? _physics;
    // Paces the scripts' FixedUpdate in a scene without physics.
    private readonly FixedTimestep _fixedStep = new();
    // Where each kinematic body was last sent, so a FixedUpdate that moves its node sends it on.
    private readonly Dictionary<PhysicsBody, Matrix4x4> _kinematicPoses = [];
    private PhysicsBody? _terrainBody;
    private readonly Action<Scene>? _applyLandscape;
    private LandscapeSettings? _boundLandscape;
    private readonly ScriptSession? _scripts;
    private readonly SaveHost _saves;
    private readonly bool _ownsSaves;
    /// <summary>The input actions when this runtime made them; a host updates and disposes its own.</summary>
    private readonly InputActions? _ownInput;
    /// <summary>As <see cref="_ownInput"/>, for the window. It keeps nothing in the settings: only a player starts with them.</summary>
    private readonly GameWindow? _ownWindow;
    /// <summary>The player options this runtime started, which it ends again.</summary>
    private readonly PlayerOptions? _ownOptions;
    private bool _disposed;
    private readonly bool _ownsMenu;
    private readonly WorldUi _worldUi;
    /// <summary>Lays out the World canvases of scenes that run without a window.</summary>
    private static readonly Lazy<BakedFont> HeadlessFont = new(static () => new(File.ReadAllBytes(SystemFonts.FindDefault())));
    private readonly bool _ownsCaptures;
    private readonly Captures _captures;

    public SceneRuntime(Application application, Scene scene, byte[]? assembly = null, SceneRuntimeResources? assets = null)
        : this(application, scene, assembly, assets, isolatedWidgets: false, sharedScripts: null) { }

    /// <param name="application">Null runs the scene without a window, graphics or sound, as the tests do: for components that need none of them.</param>
    internal SceneRuntime(Application application, Scene scene, byte[]? assembly, SceneRuntimeResources? assets,
        bool isolatedWidgets, ScriptAssembly? sharedScripts, Action<Scene>? applyLandscape = null)
    {
        _assets = assets ??= new();
        _application = application;
        _scene = scene;
        _applyLandscape = applyLandscape;
        _boundLandscape = scene.Landscape;
        _isolatedWidgets = isolatedWidgets;
        _ownsSaves = assets.Saves is null;
        _saves = assets.Saves ?? new(new SaveGames(FileSaveStorage.ForGame(null, application.Name)));
        if (assets.Input is null)
            _ownInput = application is null ? new(null)
                : new(application.ScriptInput, null, () => _saves.Games.Settings, InputHost.Of(application));
        if (assets.Window is null) _ownWindow = new(application?.WindowBackend);
        var options = assets.Options;
        if (options is null)
        {
            options = _ownOptions = application?.PlayerOptions ?? new();
            // What the player chose in another run must not change a repeatable one.
            options.Start(null, application?.IsDeterministic == true ? null : () => _saves.Games.Settings);
        }
        if (_ownInput is not null) _ownInput.Options = options;
        _previousWidgets = application?.Gui.Root.Children.ToArray() ?? [];
        _previousTheme = application?.Gui.Theme!;
        _previousTerrain = application?.Renderer.Terrain;
        var resources = new AssetManager(application?.Device!, application?.Renderer!);
        resources.BindImportedAssets(application?.Device!, application?.Renderer!, assets);
        _scriptResources.Add(resources);
        // Without an application the mixer runs only when a test asks for its samples.
        _audioDevice = application?.Audio ?? new AudioDevice(output: false);
        _audioDevice.AddObstacles(BlocksSound);
        _audio = new(_audioDevice, ReadSound, OpenAudioStream);
        PhysicsWorld CreatePhysics()
        {
            var surfaces = _services!.Surfaces;
            var world = new PhysicsWorld { Zones = scene.ForceZones, Surfaces = surfaces.Types, SurfaceContacts = surfaces.Contacts, Decompose = assets.SplitConvex ?? ConvexDecomposition.Cached };
            if (assets.CollisionMatrix is { } matrix) world.SetCollisionMatrix(matrix);
            world.Stepped += scene.StepFluidsWithPhysics;
            world.Stepping += BeforePhysicsStep;
            world.Stepped += seconds => _services?.Recorders.Step(seconds);
            scene.FluidsFollowPhysics = true;
            return world;
        }

        _ownsMenu = assets.SettingsMenu is null;
        _ownsCaptures = assets.Captures is null;
        var localization = assets.Localization ?? new();
        _services = new AppServices(application!, scene, resources, () => _physics ??= CreatePhysics(),
            node => _bodies.FirstOrDefault(entry => entry.Node == node).Body,
            node => _characters.FirstOrDefault(entry => entry.Node == node).Controller,
            node => _ragdolls.TryGetValue(node, out var ragdoll) ? ragdoll.Rig : null,
            node => _vehicles.TryGetValue(node, out var vehicle) ? vehicle.Vehicle : null,
            node => _widgets.GetValueOrDefault(node), _scriptResources.Add, assets.AssetPath, () => _scripts!, application?.CreateVideos() ?? new VideoService(), GetVideo, assets.ResolveMaterialAsset)
        {
            SceneLoader = assets.Scenes,
            Time = application?.GameTime ?? new Time(),
            SaveStore = _saves.Games,
            Input = assets.Input ?? _ownInput!,
            Problems = assets.Problems ?? new(),
            Window = assets.Window ?? _ownWindow!,
            Options = options,
            Localization = localization,
            WorldUi = _worldUi = application?.WorldUi ?? new(null, static () => HeadlessFont.Value),
            SettingsMenu = assets.SettingsMenu ?? new(application?.Gui, options, assets.Window ?? _ownWindow!, _audioDevice.Mixer, assets.Input ?? _ownInput!, () => _saves.Games.Settings, localization: localization),
            Captures = _captures = assets.Captures ?? new(application?.CaptureHost, () => _saves.Games.Location),
            PhotoMode = assets.PhotoMode ?? new(application?.Gui, _captures, assets.Input ?? _ownInput!),
            InputBindings = assets.InputBindings ?? new(key => application!.Input.Keyboards.Any(device => device.IsKeyPressed(key))),
            OpenAssetStream = assets.OpenAsset,
            HeightmapReader = assets.ReadStamp,
            FollowerOf = node => _followers.Find(entry => entry.Node == node).Follower,
            TweensOf = node => [.. _authoredTweens.Where(entry => entry.Node == node).Select(static entry => entry.Tween)],
            ShaderSource = assets.ShaderSource,
            OpenTextureStream = assets.TextureOpener ?? (assets.OpenTextureAsset is { } openTexture ? (key, srgb, normal) => () => openTexture(key, srgb, normal) : null),
            ResolveSoft = node => _deformables.TryGetValue(node, out var soft) && soft.Body.World is not null ? soft.Body : null,
            AddDeformable = AddDeformable,
            RemoveDeformable = RemoveDeformable,
            ResolveSoftWorld = GetSoftWorld,
            Animators = _animators,
            AudioOverride = _audioDevice,
            SceneAudio = _audio,
            SurfaceProbe = ProbeSurface,
            OpenStream = OpenAudioStream,
            Ground = ProbeGround,
            Clearance = CameraRoom,
            Shakes = assets.Shakes ?? new(),
            Nodes = new(AddNodes, RemoveNodes, assets.ReadPrefab),
            ModelReader = key => ReadModel(key, assets),
            KeyMaterial = assets.ResolveMaterialKey,
            CollisionMatrix2D = assets.CollisionMatrix,
            ApplyLandscape = applyLandscape is null ? null : RefreshLandscape,
        };

        localization.Changed += ShowLanguage;
        try
        {
            if (scene.ResolveSceneTexture is null)
                scene.ResolveSceneTexture = _sceneTextureResolver = (key, normal) =>
                    normal ? ResolveLinear(key, assets) : ResolveTexture(key, assets);
            if (scene.ResolveTileset is null && assets.OpenAsset is { } open)
                scene.ResolveTileset = _tilesetResolver = key =>
                {
                    using var reader = new StreamReader(open(key));
                    return Tileset.Parse(reader.ReadToEnd());
                };
            if (scene.ResolveSceneProfile is null)
                scene.ResolveSceneProfile = _profileResolver = LightProfile.Cached(_services.OpenAsset);
            if (scene.ResolveSurfaceType is null && assets.OpenAsset is { } openType)
                scene.ResolveSurfaceType = _surfaceResolver = key =>
                {
                    using var reader = new StreamReader(openType(key));
                    return SurfaceType.Parse(reader.ReadToEnd());
                };
            if (scene.ResolveWeatherProfile is null && assets.OpenAsset is { } openProfile)
                scene.ResolveWeatherProfile = _weatherResolver = key =>
                {
                    using var reader = new StreamReader(openProfile(key));
                    return WeatherProfile.Parse(reader.ReadToEnd());
                };
            if (scene.ResolveAnimatorController is null && assets.OpenAsset is { } openController)
                scene.ResolveAnimatorController = _controllerResolver = AnimatorController.Cached(openController);
            if (scene.ResolveSpriteRig is null && assets.OpenAsset is { } openRig)
                scene.ResolveSpriteRig = _spriteRigResolver = SpriteRigAsset.Cached(openRig);
            if (scene.ResolveFracture is null && assets.OpenAsset is { } openFracture)
                scene.ResolveFracture = _fractureResolver = key =>
                {
                    using var stream = openFracture(key);
                    return FractureData.Read(stream);
                };
            ConnectBreakables();
            ConnectRagdolls(assets);
            if (scene.ResolveLinearSceneTexture is null)
                scene.ResolveLinearSceneTexture = _linearTextureResolver = key => ResolveLinear(key, assets);
            if (scene.Landscape?.Collision == true)
                _terrainBody = _services.Physics.CreateHeightfield(application?.Renderer.Terrain?.Heightfield
                    ?? throw new InvalidOperationException("Bind the landscape to Renderer.Terrain before starting a scene with terrain collision."));
            NameTerrain();
            _services.AttachGroundMarks(CoveredFromSky);
            _worldUi.Add(scene, _services, main: !_saves.Additive);
            if (!_saves.Additive) _services.PhotoMode.Attach(_services);
            AddNodes(Scene.AuthoredNodes(scene.Root).ToArray());
            if (!_isolatedWidgets) application!.Gui.Theme = scene.LightUiTheme ? Theme.Light() : Theme.Dark();
            scene.FluidBodies = _services.GetBody;
            ConnectCables();
            ConnectSplines();
            _scripts = new ScriptSession(scene, application?.ScriptInput!, _services, assembly, sharedScripts);
            _saves.Games.Start(_saves, scene, _services, _scripts);
            RefreshLandscape();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AppServices App => _services;
    private static readonly Vector2 HeadlessSize = new(1280, 720);

    // A script can replace the settings during Start or Update. Keep the collider on the same field as the draw.
    private void RefreshLandscape()
    {
        if (_applyLandscape is null || ReferenceEquals(_boundLandscape, _scene.Landscape)) return;
        var previous = _application.Renderer.Terrain;
        _services.Terrain.Watch();
        _applyLandscape(_scene);
        var current = _application.Renderer.Terrain;
        if (!ReferenceEquals(previous, current) || _boundLandscape?.Collision != _scene.Landscape?.Collision)
        {
            var body = _scene.Landscape?.Collision == true ? _services.Physics.CreateHeightfield(current!.Heightfield) : null;
            _terrainBody?.Destroy();
            _terrainBody = body;
        }
        _boundLandscape = _scene.Landscape;
        NameTerrain();
    }

    /// <summary>The player created from a node's authored video component.</summary>
    public VideoPlayer? GetVideo(Node node) =>
        _videos.TryGetValue(node, out var player) && !player.IsDisposed ? player : null;

    /// <summary>Runs one frame of the scene: scripts, animation, physics and the components that follow the nodes.</summary>
    public void Update(Time time)
    {
        Simulate(time);
        LateUpdate(time);
    }

    /// <summary>The frame up to and including physics. A host with several scenes calls <see cref="LateUpdate"/> once all have simulated.</summary>
    internal void Simulate(Time time)
    {
        _scene.Cameras.Restore();
        _services.RestoreSprings();
        _saves.Games.Update(time);
        _ownInput?.Update(time.UnscaledDelta);
        _ownWindow?.Update();
        if (_application is null)
        {
            _worldUi.Route(new(), HeadlessSize, captured: true, _scene.MainCamera);
            _worldUi.Update(time.UnscaledDelta);
        }
        var animationDelta = (float)(time.Total - _lastAnimationTime);
        _lastAnimationTime = time.Total;
        _services.AdvanceAnimators(animationDelta, _scripts!);
        UpdateFollowers(time);
        _scripts!.Update(time);
        _services.Splines.Update();
        RefreshLandscape();
        _services.Terrain.Update();
        _scene.Navigation.Update(_scene.Root, time.Delta);
        _services.Systems.Update(_services.Entities, time.Delta);
        _services.Tweens.Update(time);
        foreach (var (node, controller, settings) in _characters)
            UpdateCharacter(node, controller, settings, time);
        foreach (var (node, widget) in _widgets) widget.Visible = Visible(node);
        SyncTilemaps();
        _scene.Breakables.Update(time.Delta);
        _scene.Ragdolls.Update(time.Delta);
        _services.Scene2D.ReadKeys(_application is null || _application.Gui.WantsKeyboard || _application.DebugUiWantsKeyboard ? null
            : _application.ScriptInput.Keyboards.FirstOrDefault());
        if (_physics is not null)
        {
            DriveVehicles();
            StepPhysics(time);
            FollowVehicles(time);
        }
        else
        {
            for (var steps = _fixedStep.Advance(time.Delta); steps > 0; steps--)
            {
                _scripts.FixedUpdate(_fixedStep.StepSeconds);
                _scene.Cables.Step(_fixedStep.StepSeconds);
                _services.Scene2D.Step(_fixedStep.StepSeconds, _scripts);
                _services.Recorders.Step(_fixedStep.StepSeconds);
            }
        }
        _services.Scene2D.Present(_physics?.Alpha ?? _fixedStep.Alpha);
        _scene.Cables.Alpha = _physics?.Alpha ?? _fixedStep.Alpha;
        _services.Surfaces.Update(time.Delta);
        _services.Recorders.Update(time);
    }

    /// <summary>The scripts' LateUpdate, then what follows the nodes to where they ended up this frame.</summary>
    internal void LateUpdate(Time time)
    {
        _services.SolveConstraints((float)time.Delta);
        UpdateGroundMarks((float)time.Delta);
        _scripts!.LateUpdate(time);
        _trails.Follow(time.Delta);
        _services.FollowCameras2D((float)time.Delta);
        _services.UpdateCameras(time);
        _services.FrameCameras2D();
        UpdateCameras();
        UpdateSimulation(time);
        _particles.Follow();
        foreach (var (node, flame, intensity, light) in _flames)
        {
            var visible = Visible(node);
            flame.Position = node.WorldMatrix.Translation;
            flame.Intensity = visible ? intensity : 0;
            flame.LightIntensity = visible ? light : 0;
        }
        _audio.Update(_scene);
        if (_application is not null) return;
        // A window looks once per frame drawn; without one the scene's own cameras do.
        if (_scene.Views.Count > 0 || _scene.MainCameraNode is not null)
        {
            var views = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_scene.Views);
            SceneAnimation.Look([_scene], _scene.MainCamera, views, 16f / 9, _services.Options.Graphics.Active);
            SceneLods.Choose([_scene], _scene.MainCamera, views, _services.Options.Graphics.Active);
        }
        var camera = _scene.MainCamera;
        _worldUi.Draw([camera, .. _scene.Views.Select(static view => view.Camera)], HeadlessSize);
        _audioDevice.SetListener(camera.Position, camera.Forward, camera.Up);
        _audioDevice.Update([_scene], time.UnscaledDelta);
    }

    private void AddPathCollision(Node node)
    {
        if (node.Components?.Body is not null) return;
        _services.Splines.Show(node);
        _pathBodies.Add((node, PhysicsAuthoring.CreatePath(_services.Physics, node, static item => item.MeshRenderer?.Mesh?.Source)));
    }

    private void AddFollower(Node node, PathFollowerSettings settings)
    {
        var path = ScenePaths.FollowedPath(node, settings);
        var curve = ScenePaths.Curve(path.Components!.Path!);
        var follower = new SplineFollower(curve)
        {
            Speed = settings.Speed, Mode = settings.Mode, Offset = settings.Offset,
            OrientToTangent = settings.Orient, UseScale = settings.UseScale, Distance = Math.Clamp(settings.StartDistance, 0, curve.Length),
        };
        _followers.Add((node, path, follower, settings, node.Transform.Scale));
    }

    private void UpdateFollowers(Time time)
    {
        foreach (var (node, path, follower, settings, originalScale) in _followers)
        {
            follower.Advance(time.Delta);
            var (position, rotation) = follower.Pose;
            var world = path.WorldMatrix;
            position = Vector3.Transform(position, world);
            var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
            if (Matrix4x4.Invert(parent, out var inverse))
            {
                node.Transform.Position = Vector3.Transform(position, inverse);
                if (settings.Orient && Matrix4x4.Decompose(world, out _, out var worldRotation, out _)
                    && Matrix4x4.Decompose(parent, out _, out var parentRotation, out _))
                    node.Transform.Rotation = Quaternion.Normalize(Quaternion.Inverse(parentRotation) * worldRotation * rotation);
                if (settings.UseScale) node.Transform.Scale = originalScale * follower.Frame.Scale;
            }
            if (settings.DriveCamera)
            {
                var ahead = Vector3.TransformNormal(follower.Frame.Tangent * follower.Direction, world);
                _scene.MainCamera.Position = position;
                if (settings.Orient && ahead.LengthSquared() > 1e-8f) _scene.MainCamera.LookAt(position + ahead);
            }
        }
    }

    private void AddCharacter(Node node, CharacterSettings settings)
    {
        var controller = _services.Physics.CreateCharacter(CharacterOptions.From(settings), node.WorldMatrix.Translation);
        controller.Tag = node;
        _characters.Add((node, controller, settings));
    }

    private void UpdateCharacter(Node node, CharacterController controller, CharacterSettings settings, Time time)
    {
        if (controller.IsDestroyed) return;
        if (settings.Keyboard)
        {
            var velocity = Vector3.Zero;
            if (!_application.Gui.WantsKeyboard && !_application.DebugUiWantsKeyboard && _application.ScriptInput.Keyboards.FirstOrDefault() is { } input)
            {
                var forward = new Vector3(MathF.Sin(_scene.MainCamera.Yaw), 0, -MathF.Cos(_scene.MainCamera.Yaw));
                var right = Vector3.Cross(forward, Vector3.UnitY);
                if (input.IsKeyPressed(Key.W)) velocity += forward;
                if (input.IsKeyPressed(Key.S)) velocity -= forward;
                if (input.IsKeyPressed(Key.A)) velocity -= right;
                if (input.IsKeyPressed(Key.D)) velocity += right;
                if (velocity.LengthSquared() > 0) velocity = Vector3.Normalize(velocity) * settings.MoveSpeed;
                if (input.IsKeyPressed(Key.Space) && _characterJumpHeld.Add(controller)) controller.Jump();
                if (!input.IsKeyPressed(Key.Space)) _characterJumpHeld.Remove(controller);
            }
            controller.Move(velocity, time.Delta);
        }
        var foot = controller.FootPosition;
        if (Matrix4x4.Invert(node.Parent?.WorldMatrix ?? Matrix4x4.Identity, out var inverse))
            node.Transform.Position = Vector3.Transform(foot, inverse);
        if (settings.FollowCamera) _scene.MainCamera.Position = foot + settings.CameraOffset;
    }

    private readonly HashSet<CharacterController> _characterJumpHeld = [];

    private void AddJoint(Node node, JointSettings settings)
    {
        var (nodeA, nodeB) = PhysicsAuthoring.JointBodies(node, settings);
        var a = nodeA is null ? null : _services.GetBody(nodeA);
        var b = nodeB is null ? null : _services.GetBody(nodeB);
        var transform = node.WorldMatrix;
        var frames = JointFrames.FromWorld(a, b, Vector3.Transform(settings.Offset, transform),
            Vector3.TransformNormal(settings.Axis, transform));
        var world = _services.Physics;
        var joint = settings.Kind switch
        {
            JointKind.Fixed => (PhysicsJoint)world.CreateFixedJoint(a, b, frames),
            JointKind.Hinge => world.CreateRevoluteJoint(a, b, frames),
            JointKind.Slider => world.CreatePrismaticJoint(a, b, frames),
            JointKind.Ball => world.CreateSphericalJoint(a, b, frames),
            JointKind.Distance => world.CreateDistanceJoint(a, b, frames),
            JointKind.D6 => world.CreateD6Joint(a, b, frames),
            _ => throw new ArgumentOutOfRangeException(nameof(settings.Kind)),
        };
        _joints.Add((node, joint));
        joint.Tag = node;
        joint.CollideConnected = settings.CollideConnected;
        if (settings.Breakable) joint.SetBreakLimits(settings.BreakForce, settings.BreakTorque);
        switch (joint)
        {
            case RevoluteJoint hinge:
                if (settings.Limit) hinge.SetLimit(settings.Lower, settings.Upper, settings.Spring, settings.Damping);
                if (settings.Motor) hinge.SetMotor(settings.MotorSpeed, settings.MaxMotorForce);
                break;
            case PrismaticJoint slider when settings.Limit:
                slider.SetLimit(settings.Lower, settings.Upper, settings.Spring, settings.Damping);
                break;
            case SphericalJoint ball when settings.Limit:
                ball.SetConeLimit(settings.SwingY, settings.SwingZ, settings.Spring, settings.Damping);
                break;
            case DistanceJoint distance:
                distance.SetRange(settings.Lower, settings.Limit ? settings.Upper : null);
                if (settings.Spring > 0 || settings.Damping > 0) distance.SetSpring(settings.Spring, settings.Damping);
                break;
            case D6Joint d6:
                var motion = new[] { settings.MotionX, settings.MotionY, settings.MotionZ, settings.Twist, settings.Swing1, settings.Swing2 };
                for (var index = 0; index < motion.Length; index++) d6.SetMotion((D6Axis)index, motion[index]);
                if (settings.Limit)
                {
                    for (var index = 0; index < 3; index++)
                        if (motion[index] == JointMotion.Limited) d6.SetLinearLimit((D6Axis)index, settings.Lower, settings.Upper);
                    if (settings.Twist == JointMotion.Limited) d6.SetTwistLimit(settings.Lower, settings.Upper);
                    if (settings.Swing1 == JointMotion.Limited || settings.Swing2 == JointMotion.Limited)
                        d6.SetSwingLimit(settings.SwingY, settings.SwingZ);
                }
                if (settings.Motor)
                {
                    d6.SetDrive(settings.Drive, settings.Spring, settings.Damping, settings.MaxMotorForce);
                    d6.SetDriveVelocity(settings.DriveVelocity, settings.AngularDriveVelocity);
                }
                break;
        }
    }

    private void AddParticles(Scene scene, Node node, ParticleSettings settings, SceneRuntimeResources assets) =>
        _particles.Add(scene, node, settings).Texture = settings.Texture is { } texture ? ResolveTexture(texture, assets) : null;

    private void AddFlame(Scene scene, Node node, FlameSettings settings)
    {
        var flame = CreateFlame(node, settings);
        scene.Flames.Add(flame);
        _flames.Add((node, flame, settings.Intensity, settings.LightIntensity));
    }

    private static VolumetricFlame CreateFlame(Node node, FlameSettings settings) => new()
    {
        Position = node.WorldMatrix.Translation, Radius = settings.Radius, Height = settings.Height,
        Intensity = settings.Intensity, SoftnessDistance = settings.SoftnessDistance, Temperature = settings.Temperature,
        TurbulenceSpeed = settings.TurbulenceSpeed, Seed = settings.Seed,
        LightIntensity = settings.LightIntensity, LightRange = settings.LightRange,
    };

    private void AddBody(Node node, BodySettings settings)
    {
        _bodies.Add((node, PhysicsAuthoring.CreateBody(_services.Physics, node, settings), settings.Motion));
    }

    private void StepPhysics(Time time)
    {
        foreach (var (model, rig, clip) in _ragdolls.Values)
            rig.SetAnimation(clip, (float)(time.Total + rig.ClipShift), model.Root.WorldMatrix, time.Delta);
        DriveKinematicBodies(onlyMoved: false);
        _physics!.Advance(time.Delta);
        foreach (var (_, rig, _) in _ragdolls.Values) rig.UpdateSkin();
        foreach (var (node, body, motion) in _bodies)
        {
            if (motion != BodyMotion.Dynamic || body.IsDestroyed) continue;
            body.GetInterpolatedPose(_physics.Alpha, out var position, out var rotation);
            var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
            if (!Matrix4x4.Invert(parent, out var inverse) || !Matrix4x4.Decompose(parent, out _, out var parentRotation, out _))
                continue;
            node.Transform.Position = Vector3.Transform(position, inverse);
            node.Transform.Rotation = Quaternion.Normalize(Quaternion.Inverse(parentRotation) * rotation);
        }
    }

    private void DriveKinematicBodies(bool onlyMoved)
    {
        foreach (var (node, body, motion) in _bodies)
        {
            if (motion != BodyMotion.Kinematic || body.IsDestroyed) continue;
            var world = node.WorldMatrix;
            if (onlyMoved && _kinematicPoses.TryGetValue(body, out var last) && last == world) continue;
            _kinematicPoses[body] = world;
            if (Matrix4x4.Decompose(world, out _, out var rotation, out var position)) body.SetKinematicTarget(position, rotation);
        }
    }

    private void BeforePhysicsStep(float seconds)
    {
        if (_scripts is null || _disposed) return;
        _scripts.FixedUpdate(seconds);
        _scene.Cables.Step(seconds);
        _services.Scene2D.Step(seconds, _scripts);
        SyncTilemaps();
        foreach (var item in _bodies) item.Body.Compound?.Sync();
        DriveKinematicBodies(onlyMoved: true);
        _scene.ForceZones.Refresh(_scene.Root, _scene.Wind);
        _scene.Wind.Refresh();
        _physics!.ApplyForces(_water.Count > 0 ? WaterOver : null, seconds);
        _physics.ReportTouches(_scripts);
    }

    private void AddRagdoll(Node node, HumanoidRagdollSettings settings)
    {
        var data = RagdollHumanoid.Create(settings.ArmorColor);
        var model = OwnBy(node, Model.Create(_application.Device, _application.Renderer, data));
        model.Root.Transient = true;
        node.Add(model.Root);
        _ownedModels.Add((node, model.Root));
        var rig = OwnBy(node, RagdollBuilder.Build(_services.Physics, model.GetSkinPose(0), RagdollHumanoid.Description,
            model.Root.WorldMatrix));
        foreach (var limb in rig.Bodies) limb.Owner = node;
        rig.ImpactThreshold = settings.ImpactThreshold;
        var clip = data.Animations[settings.Walk ? 1 : 0];
        rig.SetAnimation(clip, 0, model.Root.WorldMatrix, 0);
        if (settings.StartMode == HumanoidStartMode.Ragdoll) rig.EnterRagdoll();
        if (settings.StartMode == HumanoidStartMode.Powered)
            rig.EnterPowered(new(settings.DriveStiffness, settings.DriveDamping, settings.MaxDriveTorque));
        _ragdolls.Add(node, (model, rig, clip));
    }

    private static bool Visible(Node node) => node.VisibleInHierarchy;

    private ImportedModel ReadModel(string key, SceneRuntimeResources assets)
    {
        if (_models.TryGetValue(key, out var model)) return model;
        model = assets.ReadModel is { } read ? read(key)
            : assets.LoadImported is { } load ? (load(key) as ModelAsset)?.Model ?? throw new InvalidDataException($"'{key}' is not a model.")
            : GltfImporter.Import(assets.AssetPath(key));
        return _models[key] = model;
    }

    private Texture ResolveTexture(string key, SceneRuntimeResources assets)
    {
        if (assets.ResolveTexture?.Invoke(key) is { } provided) return provided;
        if (_resolvedTextures.TryGetValue(key, out var cached)) return cached;
        var handle = _services.Own(_services.Assets.AcquireTexture(assets.AssetPath(key)));
        return _resolvedTextures[key] = handle.Asset;
    }

    private Texture ResolveLinear(string key, SceneRuntimeResources assets)
    {
        if (assets.ResolveLinearTexture?.Invoke(key) is { } provided) return provided;
        if (_resolvedDecalNormals.TryGetValue(key, out var cached)) return cached;
        var handle = _services.Own(_services.Assets.AcquireTexture(assets.AssetPath(key), srgb: false));
        return _resolvedDecalNormals[key] = handle.Asset;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _services.PhotoMode.Detach(_services);
        _scripts?.Dispose();
        _worldUi?.Remove(_scene);
        _ownInput?.Dispose();
        if (_ownsMenu) _services.SettingsMenu.Detach();
        if (_ownsCaptures) _captures.Close();
        _saves.Games.Remove(_scene);
        if (_ownsSaves) _saves.Games.Close();
        if (ReferenceEquals(_scene.ResolveTileset, _tilesetResolver)) _scene.ResolveTileset = null;
        if (ReferenceEquals(_scene.ResolveSceneProfile, _profileResolver)) _scene.ResolveSceneProfile = null;
        if (ReferenceEquals(_scene.ResolveSurfaceType, _surfaceResolver)) _scene.ResolveSurfaceType = null;
        if (ReferenceEquals(_scene.ResolveWeatherProfile, _weatherResolver)) _scene.ResolveWeatherProfile = null;
        if (ReferenceEquals(_scene.ResolveAnimatorController, _controllerResolver)) _scene.ResolveAnimatorController = null;
        if (ReferenceEquals(_scene.ResolveSpriteRig, _spriteRigResolver)) _scene.ResolveSpriteRig = null;
        if (ReferenceEquals(_scene.ResolveFracture, _fractureResolver)) _scene.ResolveFracture = null;
        if (ReferenceEquals(_scene.ResolveSceneTexture, _sceneTextureResolver)) _scene.ResolveSceneTexture = null;
        if (ReferenceEquals(_scene.ResolveLinearSceneTexture, _linearTextureResolver)) _scene.ResolveLinearSceneTexture = null;
        _scene.FluidBodies = null;
        _scene.GroundMarks.Host = null;
        _scene.Animation.Release(_animators);
        _scene.Cables.Disconnect();
        _scene.Breakables.Disconnect();
        DisconnectRagdolls();
        _scene.FluidsFollowPhysics = false;
        if (_physics is not null) _physics.Stepped -= _scene.StepFluidsWithPhysics;
        DisposeSimulation();
        foreach (var (node, player) in _videos)
            if (node.Runtime.Projector is { } projector && ReferenceEquals(projector.Video, player)) projector.Video = null;
        _application?.ReleaseVideos(_services.Videos);
        _particles.Remove(_scene);
        _trails.Remove(_scene);
        foreach (var view in _cameraViews.Values) _scene.Views.Remove(view);
        if (_implicitCameraView is not null) _scene.Views.Remove(_implicitCameraView);
        foreach (var (node, item) in _monitorMaterials)
            if (node.MeshRenderer is { } renderer) renderer.Material = item.Original;
        _services.Localization.Changed -= ShowLanguage;
        foreach (var (_, text) in _authoredTexts) _scene.WorldTexts.Remove(text);
        for (var index = _flames.Count - 1; index >= 0; index--)
        {
            _scene.Flames.Remove(_flames[index].Flame);
        }
        foreach (var (owner, instance) in _ownedModels) owner.Remove(instance);
        if (_isolatedWidgets)
        {
            foreach (var widget in _widgets.Values)
                if (widget.Parent is Container parent) parent.Remove(widget);
        }
        else
        {
            _application!.Gui.ClosePopup();
            foreach (var dialog in _application.Gui.Modals.ToArray()) _application.Gui.CloseModal(dialog);
            _application.Gui.Root.Clear();
            foreach (var widget in _previousWidgets) _application.Gui.Root.Add(widget);
            _application.Gui.Theme = _previousTheme;
            // A terrain the application has taken away since may be disposed by now, so it does not come back.
            if (_application.Renderer.Terrain is not null) _application.Renderer.Terrain = _previousTerrain;
        }
        _services.Terrain.StopWatching();
        _ownOptions?.Start(null, null);
        _application?.Device.WaitIdle();
        DisposeReversed(_scriptResources);
        foreach (var resources in _nodeResources.Values) DisposeReversed(resources);
        _audioDevice.RemoveObstacles(BlocksSound);
        _services.Surfaces.Dispose();
        _audio.Dispose();
        foreach (var buffer in _sounds.Values) buffer.Dispose();
        _physics?.Dispose();
        if (_application is null) _audioDevice.Dispose();
    }
}
