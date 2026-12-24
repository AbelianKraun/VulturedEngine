using System.Numerics;

namespace Vultured.Tests;

/// <summary>Animator controllers without an editor: the asset, the transitions, the layers and what scripts hear and do.</summary>
public sealed class AnimatorControllerTests
{
    private static AnimationClip Clip(string name, float seconds, float lean = 0, bool loop = true, string bone = "Hips", params (string Name, float Time)[] markers)
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, lean);
        return new(name, [new RotationChannel(bone == "Hips" ? 0 : 1, AnimationInterpolation.Linear, [0, seconds], [turn, turn])])
        { Loop = loop, Events = [.. markers.Select(marker => new AnimationMarker(marker.Name, marker.Time))] };
    }

    /// <summary>Hips > Arm, with clips that hold one of them at an angle.</summary>
    private static ImportedModel Rig() => new("Rig",
        [new("Hips", Vector3.Zero, Quaternion.Identity, Vector3.One, -1, [1], -1, -1), new("Arm", Vector3.UnitY, Quaternion.Identity, Vector3.One, 0, [], -1, -1)],
        [0], [], [], [], [new("Skin", [0, 1], [Matrix4x4.Identity, Matrix4x4.Identity])],
        [Clip("Idle", 2), Clip("Walk", 1, 0.4f, markers: [("step", 0.5f)]), Clip("Run", 0.5f, 0.8f), Clip("Jump", 1, 1.2f, loop: false), Clip("Fall", 1, 1), Clip("Land", 0.5f, 0.2f, loop: false),
            Clip("Wave", 1, 1, bone: "Arm")]);

    private static (Animator Animator, Node Node) Play(AnimatorController? controller, AnimatorSettings? settings = null)
    {
        var node = ModelHierarchy.CreateHierarchy(Rig(), "rig.glb");
        return ((settings ?? new()).Create(ModelInstance.Bind(Rig(), node), controller), node);
    }

    private static AnimatorStateSettings State(string name, string? clip = null) => new() { Name = name, Clip = clip ?? name };
    private static AnimatorCondition When(string parameter, AnimatorComparison comparison = AnimatorComparison.On, float value = 0) => new() { Parameter = parameter, Is = comparison, Value = value };
    private static AnimatorTransitionSettings Go(string? from, string to, params AnimatorCondition[] conditions) => new() { From = from, To = to, Conditions = conditions };

    private static AnimatorController Simple(params AnimatorTransitionSettings[] transitions) => new()
    {
        Parameters =
        [
            new() { Name = "speed" }, new() { Name = "gait", Kind = AnimatorParameterKind.Int }, new() { Name = "grounded", Kind = AnimatorParameterKind.Bool, Value = 1 },
            new() { Name = "jump", Kind = AnimatorParameterKind.Trigger }, new() { Name = "hit", Kind = AnimatorParameterKind.Trigger },
        ],
        Base = new() { States = [State("Idle"), State("Walk"), State("Run"), State("Jump")], Transitions = transitions },
    };

    private static float Lean(Node root, string bone = "Hips")
    {
        var turn = root.Name == bone ? root.Transform.Rotation : root.Find(bone)!.Transform.Rotation;
        return 2 * MathF.Atan2(turn.Z, turn.W);
    }

    [Fact]
    public void A_file_that_leaves_values_out_gets_the_defaults_and_a_saved_one_reads_back_the_same()
    {
        var read = AnimatorController.Parse("""
            { "parameters": [{ "name": "jump", "kind": "Trigger" }],
              "base": { "states": [{ "name": "Idle", "clip": "Idle" }, { "name": "Jump", "clip": "Jump" }], "transitions": [{ "to": "Jump", "conditions": [{ "parameter": "jump", "is": "On" }] }] },
              "layers": [{ "name": "Upper", "machine": { "states": [{ "name": "None" }] } }] }
            """);
        Assert.All(read.Base.States, state => Assert.Equal((1f, true), (state.Speed, state.Loop)));
        Assert.Equal(0.2f, read.Base.Transitions[0].Duration);
        Assert.Equal((1f, false), (read.Layers[0].Weight, read.Layers[0].Additive));
        var json = (read with { Base = read.Base with { AnyPosition = new(3, 4) } }).ToJson();
        Assert.Equal(json, AnimatorController.Parse(json).ToJson());
        Assert.Equal(new Vector2(3, 4), AnimatorController.Parse(json).Base.AnyPosition);
    }

    [Fact]
    public void A_controller_that_contradicts_itself_is_refused()
    {
        var good = Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)));
        good.Validate();
        AnimatorController[] wrong =
        [
            good with { Base = good.Base with { Entry = "Nowhere" } },
            good with { Base = good.Base with { States = [State("Idle"), State("Idle"), State("Walk")] } },
            good with { Base = good.Base with { States = [State("Idle") with { Blend = new() { Points = [new() { Clip = "Walk" }] } }, State("Walk")] } },
            good with { Parameters = [.. good.Parameters, new() { Name = "speed" }] },
            Simple(Go("Idle", "Swim")), Simple(Go("Swim", "Idle")), Simple(Go("Idle", "Walk", When("height", AnimatorComparison.Greater))),
            Simple(Go("Idle", "Walk", When("speed"))), Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Equal, 1))), Simple(Go("Idle", "Walk", When("jump", AnimatorComparison.Off))),
            Simple(Go("Idle", "Walk") with { Duration = -1 }), Simple(Go("Idle", "Walk") with { ExitTime = float.NaN }),
            good with { Layers = [new() { Name = "Base", Machine = new() }] },
        ];
        Assert.All(wrong, controller => Assert.Throws<ArgumentException>(controller.Validate));
        Assert.Throws<InvalidDataException>(() => AnimatorController.Parse("{"));
    }

    [Fact]
    public void A_transition_starts_when_its_conditions_hold_and_blends_over_its_duration()
    {
        var (animator, node) = Play(Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1), When("grounded")) with { Duration = 0.4f }));
        animator.SetFloat("speed", 1);
        animator.Advance(0.1f);
        Assert.Equal(("Idle", null), (animator.StateMachine!.State, animator.StateMachine.Transition));

        animator.SetFloat("speed", 2.5f);
        animator.SetBool("grounded", false);
        animator.Advance(0.1f);
        Assert.Equal("Idle", animator.StateMachine.State);
        animator.SetBool("grounded", true);
        animator.Advance(0.2f);
        Assert.Equal("Walk", animator.StateMachine.State);
        var transition = animator.StateMachine.Transition!.Value;
        Assert.Equal(("Idle", "Walk", 0.4f), (transition.From, transition.To, transition.Duration));
        Assert.Equal(0.5f, transition.Progress, 4);
        Assert.Equal(0.2f, Lean(node), 3);

        animator.Advance(0.2f);
        Assert.Null(animator.StateMachine.Transition);
        Assert.Equal(0.4f, Lean(node), 3);
        var record = animator.StateMachine.History[^1];
        Assert.Equal(("Idle", "Walk", "speed > 1 (2.5), grounded is on"), (record.From, record.To, record.Reason));
    }

    [Theory]
    [InlineData(AnimatorComparison.Greater, 2, false, true)]
    [InlineData(AnimatorComparison.Less, 2, false, false)]
    [InlineData(AnimatorComparison.AtLeast, 2, true, true)]
    [InlineData(AnimatorComparison.AtMost, 2, true, false)]
    [InlineData(AnimatorComparison.Equal, 2, true, false)]
    [InlineData(AnimatorComparison.NotEqual, 2, false, true)]
    public void Whole_numbers_compare_in_every_way(AnimatorComparison comparison, float value, bool atTwo, bool atThree)
    {
        foreach (var (now, expected) in new[] { (2, atTwo), (3, atThree) })
        {
            var animator = Play(Simple(Go("Idle", "Run", When("gait", comparison, value)))).Animator;
            animator.SetInt("gait", now);
            animator.Advance(0.01f);
            Assert.Equal(expected, animator.StateMachine!.IsIn("Run"));
            Assert.Equal(now, animator.GetInt("gait"));
        }
    }

    [Fact]
    public void An_exit_time_waits_for_the_passes_and_then_for_the_conditions()
    {
        var animator = Play(Simple(Go("Idle", "Jump", When("jump")) with { Duration = 0 }, Go("Jump", "Idle") with { ExitTime = 0.9f, Duration = 0.1f },
            Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)) with { ExitTime = 2 })).Animator;
        animator.SetTrigger("jump");
        animator.Advance(0.1f);
        Assert.Equal("Jump", animator.StateMachine!.State);
        for (var frame = 0; frame < 8; frame++) animator.Advance(0.1f);
        Assert.Equal("Jump", animator.StateMachine.State);
        animator.Advance(0.1f);
        Assert.Equal("Idle", animator.StateMachine.State);

        animator.SetFloat("speed", 2);
        for (var frame = 0; frame < 38; frame++) animator.Advance(0.1f); // 3.9 of the 4 seconds of two passes.
        Assert.Equal("Idle", animator.StateMachine.State);
        animator.Advance(0.1f);
        animator.Advance(0.1f);
        Assert.Equal("Walk", animator.StateMachine.State);
    }

    [Fact]
    public void A_trigger_waits_for_a_transition_that_uses_it_and_works_once()
    {
        var animator = Play(Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)) with { Duration = 0.3f }, Go("Walk", "Jump", When("jump")) with { Duration = 0 },
            Go("Jump", "Walk") with { ExitTime = 0.2f, Duration = 0 })).Animator;
        animator.SetFloat("speed", 2);
        animator.Advance(0.1f);
        animator.SetTrigger("jump");
        animator.Advance(0.1f); // The blend to Walk is not over and cannot be interrupted.
        Assert.Equal(("Walk", true), (animator.StateMachine!.State, animator.GetBool("jump")));
        animator.Advance(0.1f);
        animator.Advance(0.1f);
        Assert.Equal(("Jump", false), (animator.StateMachine.State, animator.GetBool("jump")));
        for (var frame = 0; frame < 5; frame++) animator.Advance(0.1f);
        Assert.Equal("Walk", animator.StateMachine.State);
        animator.SetTrigger("jump");
        animator.ResetTrigger("jump");
        animator.Advance(0.1f);
        Assert.Equal("Walk", animator.StateMachine.State);
    }

    [Theory]
    [InlineData(AnimatorInterruption.None, "Walk", "Walk")]
    [InlineData(AnimatorInterruption.Source, "Jump", "Walk")]
    [InlineData(AnimatorInterruption.Destination, "Walk", "Run")]
    [InlineData(AnimatorInterruption.Either, "Jump", "Run")]
    public void The_interruption_says_whose_transitions_may_cut_in(AnimatorInterruption rule, string afterSource, string afterDestination)
    {
        // Idle has a jump before the walk; Walk has a run. Each is asked for in the middle of the blend from Idle to Walk.
        var controller = Simple(Go("Idle", "Jump", When("jump")), Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)) with { Duration = 1, Interruption = rule },
            Go("Walk", "Run", When("hit")), Go("Idle", "Run", When("gait", AnimatorComparison.Equal, 9)));
        foreach (var (trigger, expected) in new[] { ("jump", afterSource), ("hit", afterDestination) })
        {
            var animator = Play(controller).Animator;
            animator.SetFloat("speed", 2);
            animator.Advance(0.2f);
            animator.SetTrigger(trigger);
            animator.SetInt("gait", 9); // Stands after the walk in the list of Idle, so it never cuts in.
            animator.Advance(0.1f);
            Assert.Equal(expected, animator.StateMachine!.State);
        }
    }

    [Fact]
    public void An_interrupted_blend_does_not_jump()
    {
        var (animator, node) = Play(Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)) with { Duration = 0.4f, Interruption = AnimatorInterruption.Destination },
            Go("Walk", "Run", When("hit")) with { Duration = 0.4f }));
        animator.SetFloat("speed", 2);
        var last = 0f;
        for (var frame = 0; frame < 60; frame++)
        {
            if (frame == 10) animator.SetTrigger("hit");
            animator.Advance(0.02f);
            Assert.True(MathF.Abs(Lean(node) - last) < 0.06f, $"frame {frame} went from {last} to {Lean(node)}");
            last = Lean(node);
        }
        Assert.Equal(0.8f, last, 3);
    }

    [Fact]
    public void Any_state_comes_first_and_does_not_start_its_own_state_again()
    {
        var any = Go(null, "Jump", When("grounded", AnimatorComparison.Off)) with { Duration = 0 };
        var animator = Play(Simple(Go("Idle", "Walk", When("grounded", AnimatorComparison.Off)), any)).Animator;
        animator.SetBool("grounded", false);
        animator.Advance(0.1f);
        animator.Advance(0.1f);
        Assert.Equal("Jump", animator.StateMachine!.State);
        Assert.Equal(2, animator.StateMachine.History.Count);

        animator.SetController(Simple(any with { ToSelf = true }));
        for (var frame = 0; frame < 3; frame++) animator.Advance(0.1f);
        Assert.Equal(4, animator.StateMachine!.History.Count);
    }

    private static AnimatorController Nested() => Simple() with
    {
        Base = new()
        {
            States =
            [
                State("Idle"),
                new()
                {
                    Name = "Air",
                    Machine = new() { Entry = "Fall", States = [State("Rise", "Jump"), State("Fall"), State("Land")], Transitions = [Go("Fall", "Land", When("grounded")) with { Duration = 0 }] },
                },
            ],
            Transitions = [Go("Idle", "Air", When("grounded", AnimatorComparison.Off)) with { Duration = 0 }, Go("Idle", "Air/Rise", When("jump")) with { Duration = 0 },
                Go("Air/Land", "Idle") with { ExitTime = 1, Duration = 0 }, Go("Air", "Idle", When("hit")) with { Duration = 0 }],
        },
    };

    [Fact]
    public void A_nested_machine_is_entered_at_its_entry_or_at_a_named_state_and_left_from_any()
    {
        var animator = Play(Nested()).Animator;
        var machine = animator.StateMachine!;
        Assert.Equal(["Idle", "Air/Rise", "Air/Fall", "Air/Land"], machine.States);
        animator.SetTrigger("jump");
        animator.Advance(0.1f);
        Assert.Equal(("Air/Rise", true, false), (machine.State, machine.IsIn("Air"), machine.IsIn("Ai")));
        animator.SetTrigger("hit");
        animator.Advance(0.1f);
        Assert.Equal("Idle", machine.State);

        animator.SetBool("grounded", false);
        animator.Advance(0.1f);
        Assert.Equal("Air/Fall", machine.State);
        animator.SetBool("grounded", true);
        animator.Advance(0.1f);
        Assert.Equal("Air/Land", machine.State);
        for (var frame = 0; frame < 5; frame++) animator.Advance(0.1f);
        Assert.Equal("Idle", machine.State);
    }

    [Fact]
    public void Coming_into_a_machine_and_going_out_are_told_apart_from_moves_within_it()
    {
        AnimatorStateChange into = new("Base", "Idle", "Air/Rise", 0), within = new("Base", "Air/Rise", "Air/Fall", 0), again = new("Base", "Idle", "Idle", 0);
        Assert.Equal((true, true, false), (into.Enters("Air"), into.Exits("Idle"), into.Exits("Air")));
        Assert.Equal((false, false, true, true), (within.Enters("Air"), within.Exits("Air"), within.Enters("Air/Fall"), within.Exits("Air/Rise")));
        Assert.Equal((true, true), (again.Enters("Idle"), again.Exits("Idle")));
    }

    [Fact]
    public void A_blend_space_state_follows_its_parameters()
    {
        var (animator, node) = Play(Simple() with
        {
            Base = new() { States = [new() { Name = "Move", Blend = new() { Points = [new() { Clip = "Idle" }, new() { Clip = "Walk", X = 1 }, new() { Clip = "Run", X = 3 }] } }] },
        });
        animator.SetFloat("speed", 2);
        animator.Advance(0.1f);
        Assert.Equal(0.6f, Lean(node), 3);
        var flat = Play(Simple() with
        {
            Parameters = [new() { Name = "x" }, new() { Name = "y" }],
            Base = new() { States = [new() { Name = "Move", Blend = new() { ParameterX = "x", ParameterY = "y", Points = [new() { Clip = "Idle" }, new() { Clip = "Walk", X = 1 }, new() { Clip = "Run", Y = 1 }] } }] },
        });
        flat.Animator.SetFloat("y", 1);
        flat.Animator.Advance(0.1f);
        Assert.Equal(0.8f, Lean(flat.Node), 3);
    }

    [Fact]
    public void Layers_run_their_own_machine_on_their_bones_under_layers_of_scripts()
    {
        var controller = Simple(Go("Idle", "Walk", When("jump")) with { Duration = 0 }) with
        {
            Layers = [new() { Name = "Arms", Mask = ["Arm"], Machine = new() { States = [new() { Name = "None" }, State("Wave")], Transitions = [Go("None", "Wave", When("jump")) with { Duration = 0 }] } }],
        };
        var (animator, node) = Play(null);
        animator.AddLayer("Mine");
        animator.SetController(controller);
        Assert.Equal(["Base", "Arms", "Mine"], animator.Layers.Select(layer => layer.Name));
        animator.Advance(0.1f);
        Assert.Equal((0f, 0f), (Lean(node), Lean(node, "Arm")));
        animator.SetTrigger("jump"); // Both layers see it before it is spent.
        animator.Advance(0.1f);
        Assert.Equal((0.4f, 1f), (MathF.Round(Lean(node), 3), MathF.Round(Lean(node, "Arm"), 3)));
        Assert.Equal("Wave", animator.FindLayer("Arms")!.Machine!.State);

        Assert.Throws<ArgumentException>(() => animator.SetController(controller with { Layers = [new() { Name = "Mine" }] }));
        Assert.Same(controller, animator.Controller);
        animator.SetController(null);
        Assert.Equal(["Base", "Mine"], animator.Layers.Select(layer => layer.Name));
        Assert.Null(animator.StateMachine);
    }

    [Fact]
    public void An_additive_layer_adds_to_the_pose_below()
    {
        var model = Rig();
        var swing = new AnimationClip("Swing", [new RotationChannel(0, AnimationInterpolation.Linear, [0, 1], [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f)])]) { Loop = false };
        model = model with { Animations = [.. model.Animations, swing] };
        var node = ModelHierarchy.CreateHierarchy(model, "rig.glb");
        var animator = new AnimatorSettings().Create(ModelInstance.Bind(model, node), Simple() with
        {
            Base = new() { States = [State("Walk")] },
            Layers = [new() { Name = "Lean", Additive = true, Machine = new() { States = [State("Swing")] } }],
        });
        animator.Advance(1.5f);
        Assert.Equal(0.9f, Lean(node), 3);
    }

    [Fact]
    public void A_state_sets_the_speed_and_whether_its_clip_repeats()
    {
        var animator = Play(Simple() with { Base = new() { States = [State("Walk") with { Speed = 2, Loop = false }] } }).Animator;
        animator.Advance(0.25f);
        Assert.Equal((0.5f, 0.5f), (animator.Position, animator.StateMachine!.Passes));
        animator.Advance(1);
        Assert.True(animator.Base.Finished);
    }

    [Fact]
    public void A_missing_clip_or_bone_is_left_out_and_the_component_starts_the_parameters()
    {
        var controller = Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)) with { Duration = 0 }) with { Layers = [new() { Name = "Arms", Mask = ["Tail"] }] };
        controller = controller with { Base = controller.Base with { States = [State("Idle", "Gone"), State("Walk")] } };
        var problems = new List<string>();
        var (animator, _) = Play(null, new() { Parameters = [new("speed", 3)] });
        animator.SetController(controller, problems.Add);
        Assert.Equal(2, problems.Count);
        animator.Advance(0.1f);
        Assert.Equal("Walk", animator.StateMachine!.State);
    }

    [Fact]
    public void Problems_name_missing_clips_unreachable_states_and_transitions_that_never_start()
    {
        var controller = Nested();
        controller = controller with { Base = controller.Base with { States = [.. controller.Base.States, State("Lost", "Ghost")], Transitions = [.. controller.Base.Transitions, Go("Idle", "Lost")] } };
        controller = controller with { Layers = [new() { Name = "Tail", Mask = ["Tail", "Arm"] }] };
        string[] clips = [.. Rig().Animations.Select(clip => clip.Name)];
        var problems = controller.Problems().Concat(controller.Missing(clips, ["Hips", "Arm"])).Select(problem => problem.ToString()).ToArray();
        Assert.Equal(4, problems.Length);
        Assert.Contains(problems, problem => problem.Contains("no bone 'Tail'"));
        Assert.Contains(problems, problem => problem.Contains("Base/Lost") && problem.Contains("'Ghost'"));
        Assert.Contains(problems, problem => problem.Contains("Base/Lost") && problem.Contains("No transition"));
        Assert.Contains(problems, problem => problem.Contains("Idle to Lost") && problem.Contains("never starts"));
        // Rise is the only one a trigger reaches, and the transition from the whole machine counts for each state in it.
        Assert.Empty(Nested().Problems().Concat(Nested().Missing(clips, [])));
    }

    private sealed class Pilot : Behaviour
    {
        public List<string> Heard { get; } = [];
        public override void OnAnimationState(AnimatorStateChange change) 
        {
            Heard.Add($"{change.From}>{change.To}");
            if (change.Enters("Idle")) App.GetAnimator(Node)!.SetFloat("speed", 2);
        }

        public override void OnAnimationEvent(AnimationEvent marker) => Heard.Add($"{marker.Name} in {marker.State}");
    }

    [Fact]
    public void A_behaviour_drives_the_states_and_hears_them_change_before_their_markers()
    {
        var scene = new Scene();
        var app = FluidTests.Services(scene);
        var (animator, node) = Play(Simple(Go("Idle", "Walk", When("speed", AnimatorComparison.Greater, 1)) with { Duration = 0 }));
        scene.Root.Add(node);
        app.Animators[node] = animator;
        var script = new Pilot();
        using var scripts = new ScriptSession(scene, null!, app, null);
        scripts.Add(node, script);
        for (var frame = 0; frame < 3; frame++) app.AdvanceAnimators(0.3f, scripts);
        Assert.Equal([">Idle", "Idle>Walk", "step in Walk"], script.Heard);
    }

    [Fact]
    public void A_script_forces_a_state_and_the_change_is_told_on_the_next_frame()
    {
        var animator = Play(Nested()).Animator;
        var heard = new List<AnimatorStateChange>();
        animator.StateChanged += heard.Add;
        animator.Advance(0.1f);
        animator.StateMachine!.Play("Air", 0.2f);
        Assert.Equal(("Air/Fall", 1), (animator.StateMachine.State, heard.Count));
        animator.Advance(0.05f);
        Assert.Equal(new AnimatorStateChange("Base", "Idle", "Air/Fall", 0.2f), heard[^1]);
        Assert.Equal("script", animator.StateMachine.History[^1].Reason);
        Assert.Throws<ArgumentException>(() => animator.StateMachine.Play("Swim"));
        Assert.True(animator.StateMachine.Has("Air/Land") && !animator.StateMachine.Has("Air/Swim"));
    }

    [Fact]
    public void An_animator_made_in_code_plays_once_it_has_a_controller()
    {
        var animator = new Animator(ModelInstance.Bind(Rig(), ModelHierarchy.CreateHierarchy(Rig(), "rig.glb")));
        animator.SetController(Simple(Go("Idle", "Walk", When("jump")) with { Duration = 0 }));
        animator.SetTrigger("jump");
        animator.Advance(0.1f);
        Assert.Equal("Walk", animator.StateMachine!.State);
        // The component says whether its Animator starts at once.
        var waiting = Play(Simple(Go("Idle", "Walk", When("grounded"))), new() { Play = false }).Animator;
        waiting.Advance(0.1f);
        Assert.Equal((false, "Idle"), (waiting.Playing, waiting.StateMachine!.State));
    }

    [Fact]
    public void A_pause_decides_nothing()
    {
        var animator = Play(Simple(Go("Idle", "Walk", When("jump")))).Animator;
        animator.SetTrigger("jump");
        animator.Advance(0);
        Assert.Equal(("Idle", true), (animator.StateMachine!.State, animator.GetBool("jump")));
    }

    [Fact]
    public void The_component_names_a_controller_and_a_missing_one_leaves_the_model_at_rest()
    {
        var scene = new Scene { ResolveAnimatorController = AnimatorController.Cached(key => key == "Hero.animator" ? new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Nested().ToJson())) : throw new FileNotFoundException(key)) };
        ModelInstance Model() => ModelInstance.Bind(Rig(), ModelHierarchy.CreateHierarchy(Rig(), "rig.glb"));
        var first = scene.CreateAnimator(new() { Controller = "Hero.animator" }, Model());
        Assert.Equal("Idle", first.StateMachine!.State);
        Assert.Same(first.Controller, scene.CreateAnimator(new() { Controller = "Hero.animator" }, Model()).Controller);
        Assert.Null(scene.CreateAnimator(new() { Controller = "Gone.animator" }, Model()).Controller);
        Assert.Same(first.Controller, FluidTests.Services(scene).LoadAnimatorController("Hero.animator"));
    }
}
