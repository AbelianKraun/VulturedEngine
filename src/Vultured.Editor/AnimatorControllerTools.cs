namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] AnimatorControllerTools() =>
    [
        Sync("animator_controller_read", "Read an .animator file: its parameters, state machines and layers, and what in it will not work.", true, a =>
        {
            var key = a.Text("asset");
            return ControllerInfo(key, Assets.ReadAnimatorController(key));
        }, [AssetPath()]),
        Sync("animator_controller_set", "Create or change an .animator file: the state machine that an Animator component names as its controller.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var exists = File.Exists(Assets.TextureFile(key));
            var controller = Merge(exists ? Assets.ReadAnimatorController(key) : new(), a.TryGetProperty("settings", out var settings) ? settings : null);
            Assets.WriteAnimatorController(key, controller, overwrite: exists);
            return ControllerInfo(key, controller);
        }, [Value("asset", $"Path relative to Assets, ending in {AnimatorController.Extension}."),
            new Parameter("settings", "object", "previewModel; parameters [{name, kind (Float, Int, Bool, Trigger), value}]; base, a machine {entry, states, transitions}; and layers "
                + "[{name, weight, additive, mask [bones], machine}]. A state is {name, clip or blend {parameterX, parameterY, points [{clip, x, y}]} or machine, speed, loop, position {x, y}}. "
                + "A transition is {from (null for any state), to, conditions [{parameter, is (Greater, Less, AtLeast, AtMost, Equal, NotEqual, On, Off), value}], exitTime in passes of the clip, "
                + "duration, sync, interruption (None, Source, Destination, Either), toSelf}. A list replaces the whole one it had.", false)]),
    ];

    private object ControllerInfo(string key, AnimatorController controller) => new
    {
        asset = key, controller,
        states = controller.Machines.Select(item => new { layer = item.Layer, names = AnimatorGraph.Of(item.Machine).States.Select(state => state.Path) }).ToArray(),
        problems = AnimatorControllerProblems.Check(controller, Assets).Select(problem => problem.ToString()).ToArray(),
    };
}
