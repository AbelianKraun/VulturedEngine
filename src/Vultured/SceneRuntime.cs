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
    private readonly List<(Node Node, ParticleEmitter Emitter, Vector3 Direction)> _particles = [];
    private readonly List<(Node Node, TrailEmitter Emitter)> _trails = [];
    private readonly List<(Node Node, VolumetricFlame Flame, float Intensity, float Light)> _flames = [];
    private readonly List<(Node Node, AudioSource Source, AudioSourceSettings Settings)> _audio = [];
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
    private PhysicsBody? _terrainBody;
    private readonly Action<Scene>? _applyLandscape;
    private LandscapeSettings? _boundLandscape;
    private readonly ScriptSession? _scripts;
    private bool _disposed;

    public SceneRuntime(Application application, Scene scene, byte[]? assembly = null, SceneRuntimeResources? assets = null)
        : this(application, scene, assembly, assets, isolatedWidgets: false, sharedScripts: null) { }

    internal SceneRuntime(Application application, Scene scene, byte[]? assembly, SceneRuntimeResources? assets,
        bool isolatedWidgets, ScriptAssembly? sharedScripts, Action<Scene>? applyLandscape = null)
    {
        assets ??= new();
        _application = application;
        _scene = scene;
        _applyLandscape = applyLandscape;
        _boundLandscape = scene.Landscape;
        _isolatedWidgets = isolatedWidgets;
        _previousWidgets = application.Gui.Root.Children.ToArray();
        _previousTheme = application.Gui.Theme;
        _previousTerrain = application.Renderer.Terrain;
        var resources = new AssetManager(application.Device, application.Renderer);
        resources.BindImportedAssets(application.Device, application.Renderer, assets);
        _scriptResources.Add(resources);
        PhysicsWorld CreatePhysics()
        {
            var world = new PhysicsWorld();
            if (assets.CollisionMatrix is { } matrix) world.SetCollisionMatrix(matrix);
            world.Stepped += scene.StepFluidsWithPhysics;
            scene.FluidsFollowPhysics = true;
            return world;
        }

        _services = new AppServices(application, scene, resources, () => _physics ??= CreatePhysics(),
            node => _bodies.FirstOrDefault(entry => entry.Node == node).Body,
            node => _characters.FirstOrDefault(entry => entry.Node == node).Controller,
            node => _ragdolls.TryGetValue(node, out var ragdoll) ? ragdoll.Rig : null,
            node => _vehicles.TryGetValue(node, out var vehicle) ? vehicle.Vehicle : null,
            node => _widgets.GetValueOrDefault(node), _scriptResources.Add, assets.AssetPath, () => _scripts!, application.CreateVideos(), GetVideo, assets.ResolveMaterialAsset)
        {
            SceneLoader = assets.Scenes,
            InputBindings = assets.InputBindings ?? new(key => application.Input.Keyboards.Any(device => device.IsKeyPressed(key))),
            OpenAssetStream = assets.OpenAsset,
            OpenTextureStream = assets.OpenTextureAsset,
            ResolveSoft = node => _deformables.TryGetValue(node, out var soft) && soft.Body.World is not null ? soft.Body : null,
            AddDeformable = AddDeformable,
            RemoveDeformable = RemoveDeformable,
            ResolveSoftWorld = GetSoftWorld,
            Animators = _animators,
        };

        try
        {
            if (scene.ResolveSceneTexture is null)
                scene.ResolveSceneTexture = _sceneTextureResolver = (key, normal) =>
                    normal ? ResolveLinear(key, assets) : ResolveTexture(key, assets);
            if (scene.ResolveLinearSceneTexture is null)
                scene.ResolveLinearSceneTexture = _linearTextureResolver = key => ResolveLinear(key, assets);
            var nodes = Scene.AuthoredNodes(scene.Root).ToArray();
            if (nodes.Any(node => node.Components is { Body: not null } or { Character: not null } or { Path.Collision: true } or { Ragdoll: not null } or { Vehicle: not null })
                || scene.Landscape?.Collision == true) _physics = CreatePhysics();
            if (scene.Landscape?.Collision == true)
                _terrainBody = _physics!.CreateHeightfield(application.Renderer.Terrain?.Heightfield
                    ?? throw new InvalidOperationException("Bind the landscape to Renderer.Terrain before starting a scene with terrain collision."));
            foreach (var node in nodes)
            {
                if (node.Components?.NavAgent is { } nav)
                {
                    var agent = scene.Navigation.AddAgent(node);
                    agent.Destination = nav.Destination;
                    agent.Speed = nav.Speed;
                    agent.TurnSpeed = nav.TurnSpeed;
                }
                AddPresentation(node);
                if (node.Components?.Particles is { } particles) AddParticles(scene, node, particles, assets);
                if (node.Components?.Trail is { } trail) AddTrail(node, trail, assets);
                if (node.Components?.Flame is { } flame) AddFlame(scene, node, flame);
                if (node.Components?.Audio is { Clip: { } audioKey } audio) AddAudio(node, audioKey, audio, assets, application.Audio);
                if (node.Components?.Body is { } body) AddBody(node, body);
                if (node.Components?.Character is { } character) AddCharacter(node, character);
                if (node.Components?.Path is { Collision: true }) AddPathCollision(node);
                if (node.Components?.Follower is { } follower) AddFollower(node, follower);
                if (node.Components?.Widget is { } widget) AddWidget(node, widget, assets);
                if (node.Components?.Tween is { } tween) AddTween(node, tween);
                if (node.Components?.Ragdoll is { } ragdoll) AddRagdoll(node, ragdoll);
                if (node.Components?.Vehicle is { } vehicle) AddVehicle(node, vehicle);
                if (node.Components?.Animator is { Asset: { } modelKey } animator)
                    _animators[node] = animator.Create(ModelInstance.Bind(ReadModel(modelKey, assets), node));
            }
            AddMainViewForOffscreenCameras();
            foreach (var node in nodes)
            {
                BindMonitor(node, nodes);
                AddSimulation(node);
                if (node.Components?.Joint is { } joint) AddJoint(node, joint);
                if (node.Components?.Video is { File: { Length: > 0 } file } settings)
                {
                    var path = assets.AssetPath(file);
                    if (!File.Exists(path))
                    {
                        Log.Warning($"Video on '{node.Name}': file '{file}' does not exist.");
                        continue;
                    }
                    var player = _services.Videos.Open(path);
                    player.Loop = settings.Loop;
                    player.Volume = settings.Volume;
                    if (node.Runtime.Projector is { } projector) projector.Video = player;
                    else player.BindMaterial(node);
                    if (_widgets.GetValueOrDefault(node) is Image image) player.BindImage(image);
                    if (settings.Autoplay) player.Play();
                    _videos.Add(node, player);
                }
            }
            if (!_isolatedWidgets) application.Gui.Theme = scene.LightUiTheme ? Theme.Light() : Theme.Dark();
            scene.FluidBodies = _services.GetBody;
            _scripts = new ScriptSession(scene, application.ScriptInput, _services, assembly, sharedScripts);
            _scripts.Start();
            RefreshLandscape();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AppServices App => _services;

    // A script can replace the settings during Start or Update. Keep the collider on the same field as the draw.
    private void RefreshLandscape()
    {
        if (_applyLandscape is null || ReferenceEquals(_boundLandscape, _scene.Landscape)) return;
        var previous = _application.Renderer.Terrain;
        _applyLandscape(_scene);
        var current = _application.Renderer.Terrain;
        if (!ReferenceEquals(previous, current) || _boundLandscape?.Collision != _scene.Landscape?.Collision)
        {
            var body = _scene.Landscape?.Collision == true ? _services.Physics.CreateHeightfield(current!.Heightfield) : null;
            _terrainBody?.Destroy();
            _terrainBody = body;
        }
        _boundLandscape = _scene.Landscape;
    }

    /// <summary>The player created from a node's authored video component.</summary>
    public VideoPlayer? GetVideo(Node node) =>
        _videos.TryGetValue(node, out var player) && !player.IsDisposed ? player : null;

    public void Update(Time time)
    {
        var animationDelta = (float)(time.Total - _lastAnimationTime);
        _lastAnimationTime = time.Total;
        foreach (var animator in _animators.Values) animator.Advance(animationDelta);
        UpdateFollowers(time);
        _scripts!.Update(time);
        RefreshLandscape();
        _scene.Navigation.Update(_scene.Root, time.Delta);
        _services.Systems.Update(_services.Entities, time.Delta);
        _services.Tweens.Update(time);
        foreach (var (node, controller, settings) in _characters)
            UpdateCharacter(node, controller, settings, time);
        foreach (var (node, widget) in _widgets) widget.Visible = Visible(node);
        if (_physics is not null)
        {
            DriveVehicles();
            StepPhysics(time);
            FollowVehicles(time);
        }
        foreach (var (node, trail) in _trails)
        {
            if (Visible(node)) trail.Update(time.Delta, node.WorldMatrix.Translation);
            else if (trail.SampleCount > 0) trail.Clear();
        }
        UpdateCameras();
        UpdateSimulation(time);
        foreach (var (node, emitter, direction) in _particles)
        {
            emitter.Position = node.WorldMatrix.Translation;
            var transformed = Vector3.TransformNormal(direction, node.WorldMatrix);
            if (transformed.LengthSquared() > 1e-8f) emitter.Direction = transformed;
            emitter.Enabled = Visible(node);
        }
        foreach (var (node, flame, intensity, light) in _flames)
        {
            var visible = Visible(node);
            flame.Position = node.WorldMatrix.Translation;
            flame.Intensity = visible ? intensity : 0;
            flame.LightIntensity = visible ? light : 0;
        }
        foreach (var (node, source, settings) in _audio)
        {
            if (settings.Spatial) source.Position = node.WorldMatrix.Translation;
            source.Gain = Visible(node) ? settings.Gain : 0;
        }
    }

    private void AddPathCollision(Node node)
    {
        if (node.Components?.Body is not null) return;
        PhysicsAuthoring.CreatePath(_physics!, node, static item => item.MeshRenderer?.Mesh?.Source);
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
        var options = new CharacterOptions
        {
            Radius = settings.Radius,
            Height = settings.Height,
            SlopeLimitDegrees = settings.SlopeLimit,
            StepOffset = settings.StepOffset,
            JumpSpeed = settings.JumpSpeed,
            SlideOnSteepSlopes = settings.Slide,
        };
        var controller = _physics!.CreateCharacter(options, node.WorldMatrix.Translation);
        _characters.Add((node, controller, settings));
    }

    private void UpdateCharacter(Node node, CharacterController controller, CharacterSettings settings, Time time)
    {
        if (controller.IsDestroyed) return;
        if (settings.Keyboard)
        {
            var velocity = Vector3.Zero;
            if (!_application.Gui.WantsKeyboard && !_application.DebugUiWantsKeyboard && _application.Input.Keyboards.FirstOrDefault() is { } input)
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
        var world = _physics!;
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

    private void AddTrail(Node node, TrailSettings settings, SceneRuntimeResources assets)
    {
        var trail = new TrailEmitter
        {
            MinDistance = settings.MinDistance, MaxAge = settings.MaxAge, MaxPoints = settings.MaxPoints,
            MaxLength = settings.MaxLength, Width = settings.Width,
            WidthCurve = settings.WidthKeys is { Length: > 0 } keys ? new AnimationCurve(keys) : null,
            Color = new ColorGradient(settings.StartColor, settings.EndColor),
            Orientation = settings.Orientation, Up = settings.Up, MetersPerV = settings.MetersPerV,
            CornerSubdivisions = settings.CornerSubdivisions, CornerAngle = settings.CornerAngle,
            Blend = settings.Blend, SoftnessDistance = settings.SoftnessDistance,
            Texture = settings.Texture is { } texture ? ResolveTexture(texture, assets) : null,
        };
        if (Visible(node)) trail.Update(0, node.WorldMatrix.Translation);
        _trails.Add((node, trail));
        _scene.Trails.Add(trail);
    }

    private void AddParticles(Scene scene, Node node, ParticleSettings settings, SceneRuntimeResources assets)
    {
        var emitter = new ParticleEmitter(settings.Capacity, settings.Seed)
        {
            Position = node.WorldMatrix.Translation, Enabled = Visible(node), Rate = settings.Rate,
            LifetimeMin = settings.LifetimeMin, LifetimeMax = settings.LifetimeMax, Direction = settings.Direction,
            ConeAngle = settings.ConeAngle, SpeedMin = settings.SpeedMin, SpeedMax = settings.SpeedMax, Gravity = settings.Gravity,
            Drag = settings.Drag, SpinMax = settings.SpinMax, StartSize = settings.StartSize, EndSize = settings.EndSize,
            StartColor = settings.StartColor, EndColor = settings.EndColor, Blend = settings.Blend,
            SoftnessDistance = settings.SoftnessDistance, Texture = settings.Texture is { } texture ? ResolveTexture(texture, assets) : null,
        };
        if (emitter.Enabled && settings.Burst > 0) emitter.Burst(settings.Burst);
        scene.Emitters.Add(emitter);
        _particles.Add((node, emitter, settings.Direction));
    }

    private void AddFlame(Scene scene, Node node, FlameSettings settings)
    {
        var flame = new VolumetricFlame
        {
            Position = node.WorldMatrix.Translation, Radius = settings.Radius, Height = settings.Height,
            Intensity = settings.Intensity, SoftnessDistance = settings.SoftnessDistance, Temperature = settings.Temperature,
            TurbulenceSpeed = settings.TurbulenceSpeed, Seed = settings.Seed,
            LightIntensity = settings.LightIntensity, LightRange = settings.LightRange,
        };
        scene.Flames.Add(flame);
        _flames.Add((node, flame, settings.Intensity, settings.LightIntensity));
    }

    private void AddAudio(Node node, string key, AudioSourceSettings settings, SceneRuntimeResources assets, AudioDevice device)
    {
        if (!_sounds.TryGetValue(key, out var sound))
            _sounds[key] = sound = assets.ReadPcm is { } read ? new SoundBuffer(device, read(key)) : SoundBuffer.Load(device, assets.AssetPath(key));
        var source = new AudioSource(device, sound)
        {
            Loop = settings.Loop, Gain = Visible(node) ? settings.Gain : 0, Pitch = settings.Pitch,
            Position = settings.Spatial ? node.WorldMatrix.Translation : null, ReferenceDistance = settings.ReferenceDistance,
            MaxDistance = settings.MaxDistance, RolloffFactor = settings.Rolloff,
        };
        _audio.Add((node, source, settings));
        source.Play();
    }

    private void AddBody(Node node, BodySettings settings)
    {
        var body = PhysicsAuthoring.CreateBody(_physics!, node, settings, static item => item.MeshRenderer?.Mesh?.Source);
        _bodies.Add((node, body, settings.Motion));
    }

    private void StepPhysics(Time time)
    {
        foreach (var (model, rig, clip) in _ragdolls.Values)
            rig.SetAnimation(clip, (float)time.Total, model.Root.WorldMatrix, time.Delta);
        foreach (var (node, body, motion) in _bodies)
            if (motion == BodyMotion.Kinematic && !body.IsDestroyed
                && Matrix4x4.Decompose(node.WorldMatrix, out _, out var rotation, out var position))
                body.SetKinematicTarget(position, rotation);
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

    private void AddRagdoll(Node node, HumanoidRagdollSettings settings)
    {
        var data = RagdollHumanoid.Create(settings.ArmorColor);
        var model = _services.Own(Model.Create(_application.Device, _application.Renderer, data));
        model.Root.Transient = true;
        node.Add(model.Root);
        _ownedModels.Add((node, model.Root));
        var rig = _services.Own(RagdollBuilder.Build(_physics!, model.GetSkinPose(0), RagdollHumanoid.Description,
            model.Root.WorldMatrix));
        rig.ImpactThreshold = settings.ImpactThreshold;
        var clip = data.Animations[settings.Walk ? 1 : 0];
        rig.SetAnimation(clip, 0, model.Root.WorldMatrix, 0);
        if (settings.StartMode == HumanoidStartMode.Ragdoll) rig.EnterRagdoll();
        if (settings.StartMode == HumanoidStartMode.Powered)
            rig.EnterPowered(new(settings.DriveStiffness, settings.DriveDamping, settings.MaxDriveTorque));
        _ragdolls.Add(node, (model, rig, clip));
    }

    private static bool Visible(Node node)
    {
        for (Node? current = node; current is not null; current = current.Parent)
            if (!current.Visible) return false;
        return true;
    }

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
        _scripts?.Dispose();
        if (ReferenceEquals(_scene.ResolveSceneTexture, _sceneTextureResolver)) _scene.ResolveSceneTexture = null;
        if (ReferenceEquals(_scene.ResolveLinearSceneTexture, _linearTextureResolver)) _scene.ResolveLinearSceneTexture = null;
        _scene.FluidBodies = null;
        _scene.FluidsFollowPhysics = false;
        if (_physics is not null) _physics.Stepped -= _scene.StepFluidsWithPhysics;
        DisposeSimulation();
        foreach (var (node, player) in _videos)
            if (node.Runtime.Projector is { } projector && ReferenceEquals(projector.Video, player)) projector.Video = null;
        _application.ReleaseVideos(_services.Videos);
        foreach (var (_, emitter, _) in _particles) _scene.Emitters.Remove(emitter);
        foreach (var (_, emitter) in _trails) _scene.Trails.Remove(emitter);
        foreach (var view in _cameraViews.Values) _scene.Views.Remove(view);
        if (_implicitCameraView is not null) _scene.Views.Remove(_implicitCameraView);
        foreach (var (node, material) in _monitorMaterials)
            if (node.MeshRenderer is { } renderer) renderer.Material = material;
        foreach (var text in _authoredTexts) _scene.WorldTexts.Remove(text);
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
            _application.Gui.ClosePopup();
            foreach (var dialog in _application.Gui.Modals.ToArray()) _application.Gui.CloseModal(dialog);
            _application.Gui.Root.Clear();
            foreach (var widget in _previousWidgets) _application.Gui.Root.Add(widget);
            _application.Gui.Theme = _previousTheme;
            _application.Renderer.Terrain = _previousTerrain;
        }
        _application.Device.WaitIdle();
        for (var index = _scriptResources.Count - 1; index >= 0; index--) _scriptResources[index].Dispose();
        foreach (var (_, source, _) in _audio) source.Dispose();
        foreach (var buffer in _sounds.Values) buffer.Dispose();
        _physics?.Dispose();
    }
}
