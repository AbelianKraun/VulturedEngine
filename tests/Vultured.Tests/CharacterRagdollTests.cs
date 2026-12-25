using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>The ragdoll that a model gets.</summary>
public sealed class RagdollFitTests
{
    /// <summary>
    /// The mannequin as another program writes it: other names, an armature lying on its back in centimetres, and bones
    /// whose axes point anywhere.
    /// </summary>
    internal static ImportedModel Foreign(ImportedModel model, Func<string, string> name)
    {
        var rig = new AnimationRig(model);
        var random = new Random(3);
        var turned = model.Nodes.Select((_, id) => rig.IsJoint(id) ? Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 3, random.NextSingle() * 6) : Quaternion.Identity).ToArray();
        var top = Enumerable.Range(0, model.Nodes.Count).First(rig.IsJoint);
        var armature = model.Nodes.Count;
        var lying = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        var nodes = model.Nodes.Select((node, id) =>
        {
            if (!rig.IsJoint(id)) return node with { Children = [.. node.Children.Where(child => child != top)] };
            var above = id == top ? lying : rig.RestRotation(node.Parent) * turned[node.Parent];
            var from = id == top ? Vector3.Zero : rig.RestPosition(node.Parent);
            return node with
            {
                Name = name(node.Name), Parent = id == top ? armature : node.Parent, Scale = Vector3.One,
                Translation = Vector3.Transform(rig.RestPosition(id) - from, Quaternion.Inverse(above)) * 100,
                Rotation = Quaternion.Normalize(Quaternion.Inverse(above) * rig.RestRotation(id) * turned[id]),
            };
        }).Append(new("Armature", default, lying, new(0.01f), -1, [top], -1, -1)).ToArray();
        var changed = model with { Nodes = nodes, Roots = [.. model.Roots.Where(root => root != top), armature], Animations = [] };
        var rest = new Matrix4x4[nodes.Length];
        Matrix4x4 Rest(int id) => Matrix4x4.CreateScale(nodes[id].Scale) * Matrix4x4.CreateFromQuaternion(nodes[id].Rotation) * Matrix4x4.CreateTranslation(nodes[id].Translation)
            * (nodes[id].Parent < 0 ? Matrix4x4.Identity : Rest(nodes[id].Parent));
        return changed with
        {
            Skins = [.. model.Skins.Select(skin => skin with
            {
                InverseBindMatrices = [.. skin.Joints.Select((joint, index) => Matrix4x4.Invert(Rest(joint), out var inverse) ? skin.InverseBindMatrices[index] * RestOf(joint) * inverse : default)],
            })],
        };

        Matrix4x4 RestOf(int id) => Matrix4x4.CreateFromQuaternion(rig.RestRotation(id)) * Matrix4x4.CreateTranslation(rig.RestPosition(id));
    }

    internal static string Mixamo(string bone) => "mixamorig:" + (bone switch
    {
        "Pelvis" => "Hips", "Chest" => "Spine2", "UpperArm.L" => "LeftArm", "UpperArm.R" => "RightArm", "LowerArm.L" => "LeftForeArm", "LowerArm.R" => "RightForeArm",
        "UpperLeg.L" => "LeftUpLeg", "UpperLeg.R" => "RightUpLeg", "LowerLeg.L" => "LeftLeg", "LowerLeg.R" => "RightLeg", _ => bone,
    });

    [Fact]
    public void Another_skeleton_of_the_same_body_gets_the_same_ragdoll()
    {
        var other = RagdollFit.Create(Foreign(_model, Mixamo));
        var own = RagdollFit.Create(_model);
        Assert.Equal(own.Bones.Length, other.Bones.Length);
        Assert.True(Vector3.Distance(own.Forward, other.Forward) < 1e-3f);
        foreach (var bone in own.Bones)
        {
            var like = other.Find(Mixamo(bone.Bone))!;
            Assert.Equal((bone.Part, bone.Shape), (like.Part, like.Shape));
            Assert.Equal(bone.Mass, like.Mass, bone.Mass * 0.01f);
            Assert.True(Vector3.Distance(bone.BoxSize, like.BoxSize) < 0.002f && MathF.Abs(bone.Radius - like.Radius) < 0.001f, $"{bone.Bone}: {bone} {like}");
            if (bone.Joint is { } joint) Assert.Equal((joint.TwistMin, joint.TwistMax, joint.SwingY), (like.Joint!.TwistMin, like.Joint.TwistMax, like.Joint.SwingY));
        }
    }

    public static TheoryData<string, string> Skeletons => new()
    {
        { "Mixamo", "Hips Spine:Hips Spine1:Spine Spine2:Spine1 Neck:Spine2 Head:Neck HeadTop_End:Head LeftShoulder:Spine2 LeftArm:LeftShoulder LeftForeArm:LeftArm LeftHand:LeftForeArm LeftHandIndex1:LeftHand RightShoulder:Spine2 RightArm:RightShoulder RightForeArm:RightArm RightHand:RightForeArm LeftUpLeg:Hips LeftLeg:LeftUpLeg LeftFoot:LeftLeg LeftToeBase:LeftFoot RightUpLeg:Hips RightLeg:RightUpLeg RightFoot:RightLeg = Hips Spine1 Spine2 Neck Head LeftArm LeftForeArm LeftHand RightArm RightForeArm RightHand LeftUpLeg LeftLeg LeftFoot RightUpLeg RightLeg RightFoot" },
        { "Unreal", "root pelvis:root spine_01:pelvis spine_02:spine_01 spine_03:spine_02 neck_01:spine_03 head:neck_01 clavicle_l:spine_03 upperarm_l:clavicle_l upperarm_twist_01_l:upperarm_l lowerarm_l:upperarm_l hand_l:lowerarm_l clavicle_r:spine_03 upperarm_r:clavicle_r lowerarm_r:upperarm_r hand_r:lowerarm_r thigh_l:pelvis thigh_twist_01_l:thigh_l calf_l:thigh_l foot_l:calf_l ball_l:foot_l thigh_r:pelvis calf_r:thigh_r foot_r:calf_r ik_foot_root:root ik_foot_l:ik_foot_root = pelvis spine_02 spine_03 neck_01 head upperarm_l lowerarm_l hand_l upperarm_r lowerarm_r hand_r thigh_l calf_l foot_l thigh_r calf_r foot_r" },
        { "Biped", "Bip01 Bip01_Pelvis:Bip01 Bip01_Spine:Bip01_Pelvis Bip01_Spine1:Bip01_Spine Bip01_Neck:Bip01_Spine1 Bip01_Head:Bip01_Neck Bip01_L_Clavicle:Bip01_Neck Bip01_L_UpperArm:Bip01_L_Clavicle Bip01_L_Forearm:Bip01_L_UpperArm Bip01_L_Hand:Bip01_L_Forearm Bip01_R_Clavicle:Bip01_Neck Bip01_R_UpperArm:Bip01_R_Clavicle Bip01_R_Forearm:Bip01_R_UpperArm Bip01_R_Hand:Bip01_R_Forearm Bip01_L_Thigh:Bip01_Pelvis Bip01_L_Calf:Bip01_L_Thigh Bip01_L_Foot:Bip01_L_Calf Bip01_R_Thigh:Bip01_Pelvis Bip01_R_Calf:Bip01_R_Thigh Bip01_R_Foot:Bip01_R_Calf = Bip01_Pelvis Bip01_Spine1 Bip01_Neck - Bip01_Head Bip01_L_UpperArm Bip01_L_Forearm Bip01_L_Hand Bip01_R_UpperArm Bip01_R_Forearm Bip01_R_Hand Bip01_L_Thigh Bip01_L_Calf Bip01_L_Foot Bip01_R_Thigh Bip01_R_Calf Bip01_R_Foot" },
        { "Blender", "spine chest:spine head:chest upper_arm.L:chest forearm.L:upper_arm.L hand.L:forearm.L upper_arm.R:chest forearm.R:upper_arm.R hand.R:forearm.R thigh.L:spine shin.L:thigh.L foot.L:shin.L thigh.R:spine shin.R:thigh.R foot.R:shin.R = spine - chest - head upper_arm.L forearm.L hand.L upper_arm.R forearm.R hand.R thigh.L shin.L foot.L thigh.R shin.R foot.R" },
        { "VRM", "J_Bip_C_Hips J_Bip_C_Spine:J_Bip_C_Hips J_Bip_C_Chest:J_Bip_C_Spine J_Bip_C_UpperChest:J_Bip_C_Chest J_Bip_C_Neck:J_Bip_C_UpperChest J_Bip_C_Head:J_Bip_C_Neck J_Bip_L_Shoulder:J_Bip_C_UpperChest J_Bip_L_UpperArm:J_Bip_L_Shoulder J_Bip_L_LowerArm:J_Bip_L_UpperArm J_Bip_L_Hand:J_Bip_L_LowerArm J_Bip_R_Shoulder:J_Bip_C_UpperChest J_Bip_R_UpperArm:J_Bip_R_Shoulder J_Bip_R_LowerArm:J_Bip_R_UpperArm J_Bip_R_Hand:J_Bip_R_LowerArm J_Bip_L_UpperLeg:J_Bip_C_Hips J_Bip_L_LowerLeg:J_Bip_L_UpperLeg J_Bip_L_Foot:J_Bip_L_LowerLeg J_Bip_R_UpperLeg:J_Bip_C_Hips J_Bip_R_LowerLeg:J_Bip_R_UpperLeg J_Bip_R_Foot:J_Bip_R_LowerLeg = J_Bip_C_Hips J_Bip_C_Chest J_Bip_C_UpperChest J_Bip_C_Neck J_Bip_C_Head J_Bip_L_UpperArm J_Bip_L_LowerArm J_Bip_L_Hand J_Bip_R_UpperArm J_Bip_R_LowerArm J_Bip_R_Hand J_Bip_L_UpperLeg J_Bip_L_LowerLeg J_Bip_L_Foot J_Bip_R_UpperLeg J_Bip_R_LowerLeg J_Bip_R_Foot" },
        // Nobody named the middle of the limbs.
        { "Joints", "body leftshoulder:body leftarm2:leftshoulder leftwrist:leftarm2 rightshoulder:body rightarm2:rightshoulder rightwrist:rightarm2 skull:body leftthigh:body j3:leftthigh leftankle:j3 rightthigh:body j7:rightthigh rightankle:j7 = body - - - skull leftarm2 - leftwrist rightarm2 - rightwrist leftthigh j3 leftankle rightthigh j7 rightankle" },
    };

    [Theory, MemberData(nameof(Skeletons))]
    public void The_bones_are_found_by_the_names_of_common_programs(string program, string skeleton)
    {
        var (bones, wanted) = (skeleton.Split(" = ")[0].Split(' '), skeleton.Split(" = ")[1].Split(' '));
        var names = bones.Select(static bone => bone.Split(':')[0]).ToList();
        var parents = bones.Select(bone => bone.Contains(':') ? names.IndexOf(bone.Split(':')[1]) : -1).ToArray();
        var nodes = names.Select((name, id) => new ImportedNode(name, new(0, 0.1f, 0), Quaternion.Identity, Vector3.One, parents[id],
            [.. Enumerable.Range(0, names.Count).Where(child => parents[child] == id)], -1, -1)).ToArray();
        var found = RagdollFit.FindBones(new(program, nodes, [0], [], [], [], [], []));
        var parts = Enum.GetValues<RagdollPart>().Skip(1).ToArray();
        Assert.Equal(wanted, parts.Select(part => found.GetValueOrDefault(part, "-")));
    }

    private readonly ImportedModel _model = RagdollHumanoid.Create(Vector4.One);

    [Fact]
    public void The_fit_gives_a_person_the_bones_weights_and_joints_of_one()
    {
        var profile = RagdollFit.Create(_model);
        Assert.Equal(["Pelvis", "Spine", "Chest", "Head", "UpperArm.L", "LowerArm.L", "UpperArm.R", "LowerArm.R", "UpperLeg.L", "LowerLeg.L", "UpperLeg.R", "LowerLeg.R"],
            profile.Bones.Select(static bone => bone.Bone).Order(StringComparer.Ordinal).Intersect(profile.Bones.Select(static bone => bone.Bone)).OrderBy(Order));
        Assert.Null(profile.Find("Pelvis")!.Joint);
        Assert.Equal(Vector3.UnitZ, profile.Forward);
        Assert.InRange(profile.Bones.Sum(static bone => bone.Mass), 45, 170);
        Assert.Equal(profile.Find("UpperLeg.L")!.Mass, profile.Find("UpperLeg.R")!.Mass, 0.05f);
        Assert.Equal((RagdollShape.Capsule, RagdollShape.Box), (profile.Find("LowerArm.L")!.Shape, profile.Find("Chest")!.Shape));
        var elbow = profile.Find("LowerArm.L")!.Joint!;
        Assert.True(elbow.TwistMax > 100 && elbow.TwistMin > -45 && elbow.SwingY < 10, elbow.ToString());

        int Order(string name) => Array.IndexOf(["Pelvis", "Spine", "Chest", "Head", "UpperArm.L", "LowerArm.L", "UpperArm.R", "LowerArm.R", "UpperLeg.L", "LowerLeg.L", "UpperLeg.R", "LowerLeg.R"], name);
    }

    [Fact]
    public void A_profile_survives_its_file()
    {
        var profile = RagdollFit.Create(_model, new() { Mass = 80 });
        Assert.Equal(80, profile.Bones.Sum(static bone => bone.Mass), 0.5f);
        var read = RagdollProfile.Parse(profile.ToJson());
        Assert.Equal(profile.ToJson(), read.ToJson());
        Assert.Equal(profile.Bones, read.Bones);
        Assert.Equal(profile.Ignored, read.Ignored);
        Assert.Throws<InvalidDataException>(() => RagdollProfile.Parse("""{"bones":[{"bone":"A","mass":-1}]}"""));
    }

    [Fact]
    public void The_mapping_can_be_corrected()
    {
        var bones = RagdollFit.FindBones(_model);
        Assert.Equal("Pelvis", bones[RagdollPart.Pelvis]);
        bones.Remove(RagdollPart.Head);
        var profile = RagdollFit.Create(_model, new() { Bones = bones });
        Assert.Null(profile.Find("Head"));
        Assert.Throws<ArgumentException>(() => RagdollFit.Create(_model, new() { Bones = new Dictionary<RagdollPart, string> { [RagdollPart.Pelvis] = "Nowhere" } }));
    }
}

/// <summary>Imported characters that fall, get up and flinch in a running scene.</summary>
[Collection("Physics")]
public sealed class CharacterRagdollTests : IDisposable
{
    private readonly DirectoryInfo _saves = Directory.CreateTempSubdirectory("vultured-ragdolls-");
    private readonly Scene _scene = new();
    private readonly SceneRuntime _runtime;
    private readonly Time _time = new();
    private readonly ImportedModel _model = RagdollHumanoid.Create(Vector4.One);

    public CharacterRagdollTests()
    {
        _runtime = new(null!, _scene, null, new() { ReadModel = _ => _model, Options = new(), Saves = new(new SaveGames(new FileSaveStorage(_saves.FullName))) },
            isolatedWidgets: true, sharedScripts: null);
        App.Spawn(new Node("Floor") { Components = new() { Body = new() { BoxSize = new(40, 1, 40), Offset = new(0, -0.5f, 0) } } });
    }

    public void Dispose()
    {
        _runtime.Dispose();
        _saves.Delete(true);
    }

    private AppServices App => _runtime.App;

    private Node Character(Vector3 at = default, int clip = 1, RagdollSettings? settings = null, float scale = 1, Node? under = null, ImportedModel? model = null)
    {
        model ??= _model;
        var root = ModelHierarchy.CreateHierarchy(model, "mannequin.glb");
        root.Name = "Mannequin";
        root.Transform.Position = at;
        root.Transform.Scale = new(scale);
        root.Components = new() { CharacterRagdoll = settings ?? new() };
        (under ?? _scene.Root).Add(root);
        App.SetAnimator(root, new AnimatorSettings { ClipIndex = clip }.Create(ModelInstance.Bind(model, root)));
        return root;
    }

    private void Run(int frames = 1)
    {
        for (var index = 0; index < frames; index++)
        {
            _time.Advance(1 / 60f);
            _runtime.Update(_time);
        }
    }

    private static Vector3 Bone(Node character, string name) => character.Find(name)!.WorldMatrix.Translation;
    private static float Height(Node character) => Bone(character, "Head").Y - character.WorldMatrix.Translation.Y;

    [PhysXTheory]
    [InlineData("Walk")]
    [InlineData("Idle")]
    public void Joints_hold_the_pose_that_the_clips_have(string clip)
    {
        var node = Character(clip: _model.Animations.ToList().FindIndex(entry => entry.Name == clip));
        Run(20);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        var before = _model.Skins[0].Joints.Select(joint => _model.Nodes[joint].Name).ToDictionary(static name => name, name => Bone(node, name));
        Assert.True(ragdoll.Fall());
        Run(2);
        foreach (var (name, place) in before) Assert.True(Vector3.Distance(place, Bone(node, name)) < 0.12f, $"{name} jumped from {place} to {Bone(node, name)}");
    }

    [PhysXFact]
    public void A_character_falls_lies_still_and_gets_up_where_it_lies()
    {
        var node = Character(new(1, 0, 2), clip: 0);
        Run(10);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        var standing = Height(node);
        var states = new List<RagdollState>();
        ragdoll.StateChanged += _ => states.Add(ragdoll.State);
        Assert.True(ragdoll.Fall(new(0, 0, 120), "Chest"));
        Assert.False(ragdoll.Fall());
        Run(360);
        Assert.True(ragdoll.IsSettled);
        Assert.InRange(Bone(node, "Head").Y, 0, 0.45f);
        Assert.All(ragdoll.Profile!.Bones, bone => Assert.InRange(Bone(node, bone.Bone).Y, -0.05f, 0.6f));
        var lies = ragdoll.Position;
        Assert.True(lies.Z > 2.2f, $"{lies}");

        var head = Bone(node, "Head");
        Assert.True(ragdoll.GetUp(0.5f));
        Run();
        Assert.True(Vector3.Distance(head, Bone(node, "Head")) < 0.1f, $"the head jumped from {head} to {Bone(node, "Head")}");
        Run(40);
        Assert.Equal([RagdollState.Ragdoll, RagdollState.GettingUp, RagdollState.Animated], states);
        Assert.Equal(standing, Height(node), 0.05f);
        var feet = node.WorldMatrix.Translation;
        Assert.True(MathF.Abs(feet.Y) < 0.02f && Vector2.Distance(new(feet.X, feet.Z), new(lies.X, lies.Z)) < 0.3f, $"{feet} from {lies}");
    }

    [PhysXFact]
    public void It_inherits_the_speed_of_the_animation()
    {
        var node = Character();
        Run(5);
        for (var frame = 0; frame < 20; frame++)
        {
            node.Transform.Position += new Vector3(3f / 60, 0, 0);
            Run();
        }
        var ragdoll = App.GetCharacterRagdoll(node)!;
        Assert.True(ragdoll.Fall());
        Assert.InRange(ragdoll.GetBody("Chest")!.LinearVelocity.X, 2, 4);
        var from = ragdoll.Position.X;
        Run(20);
        Assert.InRange(ragdoll.Position.X - from, 0.5f, 1.4f);
    }

    [PhysXFact]
    public void A_hit_moves_the_limb_and_gives_it_back()
    {
        var (node, still) = (Character(clip: 0), Character(new(5, 0, 0), clip: 0));
        Run(10);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        RagdollImpact? felt = null;
        ragdoll.Struck += impact => felt = impact;
        Assert.True(ragdoll.Hit("LowerArm.L", new(0, 0, 8), seconds: 0.6f));
        Assert.Equal(("LowerArm.L", false), (felt!.Value.Bone, felt.Value.Fell));
        var (arm, leg, chest) = (0f, 0f, 0f);
        for (var frame = 0; frame < 36; frame++)
        {
            Run();
            arm = MathF.Max(arm, Off("LowerArm.L"));
            leg = MathF.Max(leg, Off("LowerLeg.L"));
            chest = MathF.Max(chest, Off("Chest"));
        }
        Assert.True(arm > 0.05f, $"the arm moved {arm}");
        Assert.True(leg < 1e-3f && chest < 1e-3f, $"{leg} {chest}");
        Run(6);
        Assert.Equal(RagdollState.Animated, ragdoll.State);
        Assert.True(Off("LowerArm.L") < 1e-3f, $"{Off("LowerArm.L")}");

        Assert.True(ragdoll.Hit("Chest", new(0, 0, 60)));
        (chest, leg) = (0, 0);
        for (var frame = 0; frame < 30; frame++)
        {
            Run();
            chest = MathF.Max(chest, Off("Head"));
            leg = MathF.Max(leg, Off("LowerLeg.L"));
        }
        Assert.True(chest > 0.03f && leg < 1e-3f, $"{chest} {leg}");
        Assert.False(ragdoll.Hit("Nowhere", Vector3.UnitX));

        float Off(string bone) => Vector3.Distance(Bone(node, bone) + new Vector3(5, 0, 0), Bone(still, bone));
    }

    [PhysXFact]
    public void A_hitbox_query_names_the_bone_to_hit()
    {
        var node = Character(clip: 0);
        App.Hitboxes.Fit(node);
        Run(5);
        var head = Bone(node, "Head") + new Vector3(0, 0.1f, 0);
        Assert.True(App.Hitboxes.Raycast(new(head + new Vector3(0, 0, 3), -Vector3.UnitZ), 10, out var hit));
        Assert.Equal("Head", hit.Bone);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        Assert.True(ragdoll.Hit(hit, new(0, 0, -5)));
        Assert.Equal(RagdollState.Reacting, ragdoll.State);
    }

    [PhysXFact]
    public void A_ball_knocks_it_over_and_a_light_one_makes_it_flinch()
    {
        var (hard, soft) = (Character(clip: 0), Character(new(6, 0, 0), clip: 0));
        Run(5);
        var felt = new List<RagdollImpact>();
        App.GetCharacterRagdoll(hard)!.Struck += felt.Add;
        App.GetCharacterRagdoll(soft)!.Struck += felt.Add;
        var heavy = Ball(new(0, 1.3f, 3), 12, new(0, 0, -11));
        var light = Ball(new(6, 1.3f, 3), 1.5f, new(0, 0, -11));
        Run(40);
        Assert.Contains(felt, impact => impact.Node == hard && impact.Fell && impact.By == heavy && impact.Impulse.Z < 0);
        Assert.Contains(felt, impact => impact.Node == soft && !impact.Fell && impact.By == light);
        Assert.Equal(RagdollState.Ragdoll, App.GetCharacterRagdoll(hard)!.State);
        Run(200);
        Assert.InRange(Bone(hard, "Head").Y, 0, 0.5f);
        Assert.True(Height(soft) > 1.2f);
        Assert.Equal(RagdollState.Animated, App.GetCharacterRagdoll(soft)!.State);

        Node Ball(Vector3 at, float mass, Vector3 velocity)
        {
            var ball = new Node("Ball") { Components = new() { Body = new() { Motion = BodyMotion.Dynamic, Mass = mass, Shape = BodyShape.Sphere, Radius = 0.2f } } };
            ball.Transform.Position = at;
            App.Spawn(ball);
            App.GetBody(ball)!.LinearVelocity = velocity;
            return ball;
        }
    }

    /// <summary>A ragdoll moves the bones of its model, which a scene does not count among its nodes.</summary>
    [PhysXFact]
    public void The_checksum_of_a_session_knows_where_its_bodies_are()
    {
        var node = Character();
        Run(3);
        App.GetCharacterRagdoll(node)!.Fall();
        Run(2);
        var sums = new SessionSum([]);
        var before = sums.Sum([App]);
        Assert.Equal(before, sums.Sum([App]));
        var hand = App.GetCharacterRagdoll(node)!.GetBody("LowerArm.L")!;
        hand.SetPose(hand.Position + new Vector3(0, 1e-3f, 0), hand.Rotation);
        Assert.NotEqual(before, sums.Sum([App]));
    }

    [PhysXFact]
    public void An_explosion_knocks_it_over_and_throws_it_as_one()
    {
        var (near, far) = (Character(clip: 0), Character(new(0, 0, -3.4f), clip: 0));
        Run(5);
        Assert.True(App.Explode(new(0, 0.2f, 1.2f), 5, 500) > 0);
        var (thrown, flinches) = (App.GetCharacterRagdoll(near)!, App.GetCharacterRagdoll(far)!);
        Assert.Equal((RagdollState.Ragdoll, RagdollState.Reacting), (thrown.State, flinches.State));
        Assert.All(thrown.Profile!.Bones, bone => Assert.True(thrown.GetBody(bone.Bone)!.LinearVelocity.Length() < 12, $"{bone.Bone} {thrown.GetBody(bone.Bone)!.LinearVelocity}"));
        Run(180);
        Assert.True(thrown.Position.Z < -0.5f, $"{thrown.Position}");
        Assert.Equal(RagdollState.Animated, flinches.State);
    }

    [PhysXFact]
    public void A_character_controller_stands_aside_until_it_gets_up()
    {
        var body = new Node("Body") { Components = new() { Character = new() { Keyboard = false } } };
        body.Transform.Position = new(0, 0.05f, 0);
        App.Spawn(body);
        var node = Character(clip: 0, under: body);
        var controller = App.GetCharacter(body)!;
        for (var frame = 0; frame < 30; frame++)
        {
            controller.Move(new(0, 0, 1), 1 / 60f);
            Run();
        }
        Assert.True(controller.FootPosition.Z > 0.35f, $"its own bodies hold it at {controller.FootPosition}");
        var ragdoll = App.GetCharacterRagdoll(node)!;
        Assert.True(ragdoll.Fall(new(0, 0, 150), "Chest"));
        var fell = controller.FootPosition;
        controller.Move(new(0, 0, 5), 0.1f);
        Assert.Equal(fell, controller.FootPosition);
        Run(300);
        Assert.InRange(Bone(node, "Head").Y, 0, 0.5f);
        Assert.True(ragdoll.GetUp(0.3f));
        Run(30);
        Assert.True(Vector3.Distance(fell, controller.FootPosition) > 0.2f, $"{controller.FootPosition}");
        Assert.True(MathF.Abs(controller.FootPosition.Y) < 0.1f);
        controller.Move(new(0, 0, 1), 1 / 60f);
        Assert.True(Height(node) > 1.2f);
    }

    [PhysXFact]
    public void It_gets_up_by_itself_and_plays_a_clip_first()
    {
        var node = Character(clip: 0, settings: new() { GetUpAfter = 0.2f, GetUpTime = 0.3f, FaceUpClip = "Walk", FaceDownClip = "Walk" });
        Run(5);
        var animator = App.GetAnimator(node)!;
        App.GetCharacterRagdoll(node)!.Fall(new(30, 0, 60), "Head");
        for (var frame = 0; frame < 900 && App.GetCharacterRagdoll(node)!.State != RagdollState.GettingUp; frame++) Run();
        Assert.Equal((RagdollState.GettingUp, 1), (App.GetCharacterRagdoll(node)!.State, animator.Base.ClipIndex));
        for (var frame = 0; frame < 300 && App.GetCharacterRagdoll(node)!.State != RagdollState.Animated; frame++) Run();
        Assert.Equal((0, true), (animator.Base.ClipIndex, animator.Base.Loop));
    }

    [PhysXFact]
    public void A_ragdoll_that_moves_is_posed_while_nobody_looks()
    {
        var eye = new Node("Eye") { Components = new() { Camera = new() { Main = true } } };
        eye.Transform.Position = new(0, 1, -30);
        _scene.Lighting = _scene.Lighting with { ShadowDistance = 0 };
        _scene.Root.Add(eye);
        var node = Character(settings: new() { FollowAnimation = false });
        var animator = App.GetAnimator(node)!;
        Run(5);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        Assert.True(App.GetCharacterRagdoll(node)!.Fall());
        var before = Bone(node, "Head").Y;
        Run(60);
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);
        Assert.True(Bone(node, "Head").Y < before - 0.3f);
        Assert.True(Vector3.Distance(animator.MotionBounds.Center, App.GetCharacterRagdoll(node)!.Position) < 0.5f);
    }

    [PhysXFact]
    public async Task A_save_brings_back_how_it_lies()
    {
        var node = Character(clip: 0);
        node.Components = node.Components! with { Saveable = new() };
        Run(5);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        ragdoll.Fall(new(0, 0, 80), "Chest");
        Run(200);
        var (head, hand) = (Bone(node, "Head"), Bone(node, "LowerArm.R"));
        await App.Saves.Save("lies");
        ragdoll.Reset();
        Run(10);
        Assert.True(Height(node) > 1.2f);
        await App.Saves.Save("stands");
        await Load("lies");
        Assert.Equal(RagdollState.Ragdoll, ragdoll.State);
        Assert.True(Vector3.Distance(head, Bone(node, "Head")) < 0.03f && Vector3.Distance(hand, Bone(node, "LowerArm.R")) < 0.03f, $"{head} {Bone(node, "Head")}");
        await Load("stands");
        Assert.Equal(RagdollState.Animated, ragdoll.State);
        Assert.True(Height(node) > 1.2f);

        async Task Load(string slot)
        {
            var load = App.Saves.Load(slot);
            Run(3);
            await load;
        }
    }

    [PhysXFact]
    public void Its_bodies_leave_with_it()
    {
        Run();
        var bodies = App.Physics.Bodies.Count;
        var taken = SelfCollision.Taken;
        var node = Character();
        Run(3);
        Assert.Equal(bodies + 12, App.Physics.Bodies.Count);
        App.GetCharacterRagdoll(node)!.Fall();
        Run(3);
        App.Destroy(node);
        Assert.Equal((bodies, taken), (App.Physics.Bodies.Count, SelfCollision.Taken));
        node = Character();
        Run(3);
        node.Components = node.Components! with { CharacterRagdoll = null };
        Run(2);
        Assert.Null(App.GetCharacterRagdoll(node));
        Assert.Equal(bodies, App.Physics.Bodies.Count);
    }

    [PhysXFact]
    public void Knees_and_elbows_bend_one_way()
    {
        for (var turn = 0; turn < 8; turn++)
        {
            var node = Character(new(turn * 4 - 14, 0, 0));
            Run(1 + turn * 7);
            var angle = turn * MathF.Tau / 8;
            App.GetCharacterRagdoll(node)!.Fall(new(MathF.Cos(angle) * 160, 20, MathF.Sin(angle) * 160), turn % 2 == 0 ? "Chest" : "Pelvis");
        }
        for (var frame = 0; frame < 240; frame++)
        {
            Run();
            // The joints close to their limits in the first half second.
            if (frame < 40) continue;
            foreach (var node in App.Ragdolls.Characters)
            {
                foreach (var side in new[] { "L", "R" })
                {
                    // Towards the back for a shin, towards the front for a forearm.
                    Assert.InRange(Bend($"UpperLeg.{side}", $"LowerLeg.{side}"), -15, 155);
                    Assert.InRange(-Bend($"UpperArm.{side}", $"LowerArm.{side}"), -15, 160);
                }

                float Bend(string above, string below)
                {
                    var (a, b) = (Turn(above), Turn(below));
                    var local = Quaternion.Normalize(Quaternion.Inverse(a) * b);
                    return float.RadiansToDegrees(2 * MathF.Atan2(local.X * MathF.Sign(local.W), MathF.Abs(local.W)));
                }

                Quaternion Turn(string bone) => App.GetCharacterRagdoll(node)!.GetBody(bone)!.Rotation;
            }
        }
        Assert.All(App.Ragdolls.Characters, node => Assert.InRange(Bone(node, "Head").Y, 0, 0.5f));
    }

    [PhysXFact]
    public void A_skeleton_with_other_axes_and_units_falls_and_gets_up_alike()
    {
        var (own, other) = (Character(clip: -1), Character(new(6, 0, 0), clip: -1, model: RagdollFitTests.Foreign(_model, RagdollFitTests.Mixamo)));
        Run(3);
        string[] bones = ["Pelvis", "Chest", "Head", "LowerArm.L", "LowerLeg.R"];
        Same(0.01f);
        foreach (var (node, chest) in new[] { (own, "Chest"), (other, "mixamorig:Spine2") }) Assert.True(App.GetCharacterRagdoll(node)!.Fall(new(0, 0, 120), chest));
        Run(20);
        Same(0.1f);
        Run(220);
        Assert.InRange(Bone(other, "mixamorig:Head").Y, 0, 0.5f);
        foreach (var node in new[] { own, other }) Assert.True(App.GetCharacterRagdoll(node)!.GetUp(0.3f));
        Run(25);
        Assert.Equal(Height(own), Bone(other, "mixamorig:Head").Y, 0.03f);

        void Same(float tolerance) => Assert.All(bones, bone => Assert.True(Vector3.Distance(Bone(own, bone) + new Vector3(6, 0, 0), Bone(other, RagdollFitTests.Mixamo(bone))) < tolerance,
            $"{bone}: {Bone(own, bone)} {Bone(other, RagdollFitTests.Mixamo(bone))}"));
    }

    [PhysXFact]
    public void A_pooled_character_comes_back_on_its_feet()
    {
        var prefab = ModelHierarchy.CreateHierarchy(_model, "mannequin.glb");
        prefab.Components = new() { Animator = new() { Asset = "mannequin.glb", ClipIndex = 0 }, CharacterRagdoll = new() };
        App.Prefabs.Register("guard", prefab);
        var first = App.Prefabs.Spawn("guard", new(2, 0, 0));
        Run(5);
        Assert.True(App.GetCharacterRagdoll(first)!.Fall(new(0, 0, 100), "Chest"));
        Run(120);
        var bodies = App.Physics.Bodies.Count;
        App.Prefabs.Despawn(first);
        Run(2);
        Assert.Equal(bodies - 12, App.Physics.Bodies.Count);

        var again = App.Prefabs.Spawn("guard", new(-2, 0, 0));
        Run(3);
        Assert.Same(first, again);
        Assert.Equal(RagdollState.Animated, App.GetCharacterRagdoll(again)!.State);
        Assert.True(Height(again) > 1.2f);
        Assert.True(App.GetCharacterRagdoll(again)!.Fall());
        Run(120);
        Assert.InRange(Bone(again, "Head").Y, 0, 0.6f);
    }

    [PhysXFact]
    public void A_scaled_character_falls_like_its_size()
    {
        var node = Character(clip: 0, scale: 2);
        Run(5);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        Assert.Equal(ragdoll.Profile!.Find("Chest")!.Mass * 8, ragdoll.GetBody("Chest")!.Mass, 0.1f);
        ragdoll.Fall(new(0, 0, 900), "Chest");
        Run(400);
        Assert.InRange(Bone(node, "Head").Y, 0, 0.9f);
        ragdoll.GetUp(0.2f);
        Run(20);
        Assert.True(Height(node) > 2.4f, $"{Height(node)}");
    }

    [PhysXFact]
    public void Create_registers_a_profile_that_the_component_uses()
    {
        var node = Character();
        node.Components = new();
        var profile = App.Ragdolls.Create(node, new() { Mass = 60 }, "fighter");
        Run(2);
        Assert.Same(profile, App.GetCharacterRagdoll(node)!.Profile);
        Assert.Same(profile, App.Ragdolls.Get("fighter"));
        Assert.Contains(node, App.Ragdolls.Characters);
        App.Ragdolls.Register("fighter", profile.With(profile.Find("Head")! with { Mass = 9 }));
        Run(2);
        Assert.Equal(9, App.GetCharacterRagdoll(node)!.GetBody("Head")!.Mass, 0.01f);
        Assert.Throws<ArgumentException>(() => App.Ragdolls.Create(new Node("Empty")));
    }

    [PhysXTheory]
    [InlineData("fall"), InlineData("hit"), InlineData("ball"), InlineData("explosion")]
    public void A_handler_may_destroy_the_character(string blow)
    {
        foreach (var struck in new[] { false, true })
        {
            var node = Character(clip: 0);
            Run(5);
            var ragdoll = App.GetCharacterRagdoll(node)!;
            if (struck) ragdoll.Struck += _ => App.Destroy(node);
            else ragdoll.StateChanged += _ => App.Destroy(node);
            switch (blow)
            {
                case "fall": Assert.True(ragdoll.Fall(new(0, 0, 40), "Chest")); break;
                case "hit": Assert.True(ragdoll.Hit("Head", new(0, 0, 10))); break;
                case "explosion": App.Explode(new(0, 0.2f, 1.2f), 5, 500); break;
                default:
                    var ball = new Node("Ball") { Components = new() { Body = new() { Motion = BodyMotion.Dynamic, Mass = 12, Shape = BodyShape.Sphere, Radius = 0.2f } } };
                    ball.Transform.Position = new(0, 1.3f, 3);
                    App.Spawn(ball);
                    App.GetBody(ball)!.LinearVelocity = new(0, 0, -11);
                    break;
            }
            Run(40);
            Assert.DoesNotContain(node, App.Ragdolls.Characters);
            Assert.False(ragdoll.Fall());
        }
    }

    [PhysXFact]
    public void A_profile_registered_late_reaches_the_character_that_waits_for_it()
    {
        var node = Character(settings: new() { Profile = "guard" });
        Run(3);
        Assert.False(App.GetCharacterRagdoll(node)!.Available);
        App.Ragdolls.Register("guard", RagdollFit.Create(_model));
        Assert.True(App.GetCharacterRagdoll(node)!.Available);
        Assert.True(App.GetCharacterRagdoll(node)!.Fall());
    }

    [PhysXFact]
    public void A_scene_leaves_the_characters_of_others_alone()
    {
        var gone = Character();
        Run(2);
        App.Destroy(gone);
        Assert.False(App.GetCharacterRagdoll(gone)!.Fall());
        Assert.DoesNotContain(gone, App.Ragdolls.Characters);

        var loose = ModelHierarchy.CreateHierarchy(_model, "mannequin.glb");
        loose.Components = new() { CharacterRagdoll = new() };
        App.GetCharacterRagdoll(loose);
        Assert.DoesNotContain(loose, App.Ragdolls.Characters);
    }

    [PhysXFact]
    public void Its_layer_changes_while_it_lies()
    {
        var node = Character();
        Run(3);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        ragdoll.Fall();
        Run(3);
        node.Components = node.Components! with { CharacterRagdoll = new() { Layer = 5 } };
        Run(2);
        Assert.Equal((RagdollState.Ragdoll, 5), (ragdoll.State, ragdoll.GetBody("Chest")!.Layer));
    }

    [PhysXFact]
    public void Losing_the_ragdoll_while_it_gets_up_gives_the_clip_back()
    {
        var node = Character(clip: 0, settings: new() { FaceUpClip = "Walk", FaceDownClip = "Walk" });
        Run(5);
        var animator = App.GetAnimator(node)!;
        App.GetCharacterRagdoll(node)!.Fall(new(0, 0, 60), "Head");
        Run(120);
        Assert.True(App.GetCharacterRagdoll(node)!.GetUp());
        Assert.Equal(1, animator.Base.ClipIndex);
        node.Components = node.Components! with { CharacterRagdoll = null };
        Run(2);
        Assert.Equal((0, true), (animator.Base.ClipIndex, animator.Base.Loop));
    }

    private static AnimatorController Controller => new()
    {
        Parameters = [new() { Name = "speed" }, new() { Name = "attack", Kind = AnimatorParameterKind.Trigger }],
        Base = new()
        {
            States =
            [
                new() { Name = "Move", Blend = new() { ParameterX = "speed", Points = [new() { Clip = "Idle" }, new() { Clip = "Walk", X = 2 }] }, Speed = 1.5f },
                new() { Name = "Attack", Clip = "Walk", Loop = false },
            ],
            Transitions = [new() { From = "Move", To = "Attack", Duration = 0.1f, Conditions = [new() { Parameter = "attack", Is = AnimatorComparison.On }] }],
        },
    };

    [PhysXTheory, InlineData(false), InlineData(true)]
    public void A_controller_goes_on_where_the_character_gets_up(bool attacking)
    {
        var node = Character(settings: new() { GetUpTime = 0.3f, FaceUpClip = "Idle", FaceDownClip = "Idle" });
        var animator = App.GetAnimator(node)!;
        animator.SetController(Controller);
        animator.SetFloat("speed", 1);
        if (attacking) animator.SetTrigger("attack");
        Run(5);
        Assert.Equal(attacking ? "Attack" : "Move", animator.StateMachine!.State);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        ragdoll.Fall(new(0, 0, 60), "Head");
        Run(120);
        Assert.True(ragdoll.GetUp());
        // It hears of an attack while the clip gets it up, and waits.
        if (!attacking) animator.SetTrigger("attack");
        Run(2);
        Assert.Equal(("Move", 0), (animator.StateMachine.State, animator.Base.ClipIndex));
        for (var frame = 0; frame < 300 && ragdoll.State != RagdollState.Animated; frame++) Run();
        Assert.Equal(RagdollState.Animated, ragdoll.State);
        Assert.Equal(("Move", "Move"), (animator.StateMachine.State, animator.Base.BlendSpace?.Settings.Name));
        Run(30);
        Assert.Equal(attacking ? "Move" : "Attack", animator.StateMachine.State);
        Assert.True(Height(node) > 1.2f);
    }

    [PhysXFact]
    public void A_flinch_lies_over_the_states_of_a_controller()
    {
        var node = Character();
        var animator = App.GetAnimator(node)!;
        animator.SetController(Controller);
        Run(5);
        var calm = Turn();
        var ragdoll = App.GetCharacterRagdoll(node)!;
        Assert.True(ragdoll.Hit("Head", new(0, 0, 25), seconds: 0.6f));
        animator.SetTrigger("attack");
        Run(12);
        Assert.Equal((RagdollState.Reacting, "Attack"), (ragdoll.State, animator.StateMachine!.State));
        Assert.True(MathF.Abs(Quaternion.Dot(calm, Turn())) < 0.995f, $"{calm} {Turn()}");
        Run(60);
        Assert.Equal((RagdollState.Animated, "Attack"), (ragdoll.State, animator.StateMachine.State));

        Quaternion Turn() => Quaternion.CreateFromRotationMatrix(node.Find("Head")!.WorldMatrix);
    }
}
