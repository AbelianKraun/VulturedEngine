# State machines and behaviour trees

A logic graph decides what a character or a machine does next. There are two kinds:

- A **state machine** is in one state at a time and goes to another when something happens: a door, a boss with phases, the flow of a level.
- A **behaviour tree** looks for the most urgent thing it can do, over and over: a guard that patrols until it sees somebody.

Both are files under `Assets/` (`.statemachine` and `.behaviourtree`), use the same tasks and conditions, and keep their values on a typed blackboard. Programmers write tasks in C#, designers put them together in the editor. The desktop and web players run them with the same code.

## Start one

1. In the asset browser choose **New → State machine** or **New → Behaviour tree**. The Logic graph window opens. Later, double-click the file or use **View → Logic graph**.
2. Right-click the canvas to add states or nodes, and drag from the dot of one to another to connect them.
3. Add a **State machine** or **Behaviour tree** component (Gameplay group) to a node and choose the file.
4. Set the start values that belong to this node, such as the enemy it looks for.

A node can have one of each. Many nodes can use the same file.

## The blackboard

A graph declares its values with a name, a type (`Bool`, `Int`, `Float`, `Text`, `Vector` or `Node`) and a default. The component can give each node other start values. It is the only place to name nodes of the scene, because a graph is shared by scenes.

A value is empty until something sets it. An empty number reads as 0 and an empty node as null, and **Value is set** tells the difference.

## State machines

A state has tasks for three moments. **Enter** and **Exit** tasks run for one step, in order. **Update** tasks run together while the state is active, each until it ends.

A state can hold a machine of its own: `Fight` with `Aim` and `Reload` in it. The path of the inner state is `Fight/Reload`. Right-click the canvas and choose **Add nested machine**, or press **Put states inside** on a state. Double-click such a state to go into it.

A transition is taken when everything it asks for holds:

- **On event**: the event was sent since the last step
- **Conditions**: all of them hold
- **After**: the state has been active for this many seconds
- **When the state is**: at any time, or once the state is done. A state is done when its update tasks have ended and the machine in it has reached a final state. **Succeeded** and **Failed** also ask how the tasks ended.

Transitions are tried in their order in the list. Those of an outer machine come before those of the machine in it, and those from **Any state** before those of a single state. A machine takes one transition a step at most.

A state with **Ends the machine** on ends its machine. In the outermost machine it ends the graph.

A **history** state stands for the state that was active last. Send a guard from anywhere to `Talk` and then to a history state, and it goes on with what it did before. **Deep** history also remembers the machines inside that state.

## Behaviour trees

A tree runs from the top down and from left to right. Each node succeeds, fails or is still running.

| Node | What it does |
| --- | --- |
| **Sequence** | Runs its children in order until one fails |
| **Selector** | Tries its children in order until one succeeds |
| **Parallel** | Runs its children together. **All** needs every one to succeed, **Any** needs one |
| **Guard** | Lets its child run only while its conditions hold |
| **Inverter** | Turns success into failure and the other way round |
| **Succeed** | Succeeds when its child ends |
| **Repeat** | Runs its child again, a number of times, for ever, or until it succeeds or fails |
| **Cooldown** | Fails for some seconds after its child ended |
| **Time limit** | Breaks its child off after some seconds and fails |
| **Task** | Does something |

**Breaks off** says what a guard breaks off when its conditions change:

- **Self**: its own child, once the conditions no longer hold
- **Lower priority**: the later children of the selector it is in, once the conditions begin to hold
- **Both**, or **None**: the conditions count only when the child begins

A guard that patrols and chases is a selector with two children: a guard node `Sees the intruder` that breaks off **Both** with the chase below it, then the patrol.

The tree starts again in the next step after it ends. Turn **Loop** off on the component to run it once.

## Built-in tasks and conditions

| Task | What it does |
| --- | --- |
| **Move to** | Walks to a point or after a node, along the [navigation mesh](EDITOR.md) when the scene has one and straight ahead when not. A node with a Character walks with its controller. Fails when there is no way, or when it has been stuck for two seconds |
| **Look at** | Turns to face a point or a node |
| **Wait** | Succeeds after a time, with a random spread if you want one |
| **Play animation** | Plays a clip or a blend space of the Animator |
| **Set animator parameter** | Sets a number, a bool or a trigger of an [animator controller](ANIMATOR_CONTROLLER.md) |
| **Play sound** | Plays a sound at the node or without a place |
| **Start dialogue** | Starts a [dialogue](DIALOGUE.md) with the node, or the one of its **Dialogue** component, and can wait for its end |
| **Set value** | Writes, counts, copies or empties a value of the blackboard |
| **Send event** | Sends an event to the graphs and scripts of this node or another |
| **Run graph** | Runs another state machine or behaviour tree as a part of this one |

A graph under **Run graph** works on the same blackboard. A value that both declare is one value, and must have the same type in both.

The conditions are **Compare value**, **Value is set**, **Is near** (with a view angle) and **Event was sent**. Any condition can be turned round with **Not**.

## Write a task or a condition

Derive from `LogicTask` or `LogicCondition` and add `[LogicNode]`. The class then appears in the menus of the editor. Its public fields are the properties of the node, with the same types and attributes as [script fields](EDITOR.md#script-fields).

```csharp
[LogicNode("Open door", "Doors", Description = "Slides the door up.")]
public sealed class OpenDoor : LogicTask
{
    [BlackboardKey(BlackboardType.Node)] public string Door = "door";
    [Range(0, 10)] public float Height = 3;
    [Range(0.1, 20)] public float Speed = 2;

    public override LogicStatus Update(Time time)
    {
        if (Blackboard.Get<Node>(Door) is not { } door) return LogicStatus.Failed;
        var position = door.Transform.Position;
        position.Y = Math.Min(position.Y + Speed * time.Delta, Height);
        door.Transform.Position = position;
        return position.Y >= Height ? LogicStatus.Succeeded : LogicStatus.Running;
    }
}

[LogicNode("Is high up", "World")]
public sealed class IsHighUp : LogicCondition
{
    public float Height = 10;
    public override bool Check() => Node.WorldMatrix.Translation.Y > Height;
}
```

- `Enter` runs before the first `Update`, `Exit` after the last one, also when the task is broken off. `Created` and `Released` run once for the graph.
- `Node`, `Scene`, `App`, `Blackboard` and `Runner` are there from `Created` on.
- `[BlackboardKey]` makes a text field a choice among the values of the graph. Name the node of a scene through the blackboard: a field of type `Node` cannot, because the file is shared.
- Each node of the graph and each character has its own object, so private fields are safe to use. Do not allocate in `Update` or `Check`; the graph itself does not.
- `Save` and `Load` keep the progress of a task in a [saved game](SAVES.md). Without them, `Enter` runs again after a load.

## From a script

```csharp
public sealed class Alarm : Behaviour
{
    public Node Guard = null!;

    public void Ring()
    {
        var tree = App.GetBehaviourTree(Guard)!;
        tree.Blackboard.Set("lead", Node.WorldMatrix.Translation);
        tree.Send("noise");
        if (tree.IsIn("Chase")) Log.Info("It is busy.");
    }

    // A Send event task sent something to this node.
    public override void OnLogicEvent(LogicEvent raised)
    {
        if (raised.Name == "arrested") Log.Info($"Caught by {raised.Runner.Node.Name}.");
    }
}
```

`App.GetStateMachine(node)` and `App.GetBehaviourTree(node)` return the `LogicRunner` of the component:

- `Start()`, `Stop()` and `IsPaused`. `Start` begins from the start, with the blackboard as the component gives it.
- `Send(name)`. The graph sees the event in the next step, once. A graph that starts by itself hears in its first step what was sent before. A stopped graph hears nothing.
- `Blackboard.Get<T>`, `Set`, `Clear`, `IsSet` and `Changed`
- `ActiveState` and `StateSeconds` of a state machine, `RunningNodes` of a tree, and `IsIn(name)` for both
- `Status`, `Seconds`, `History` with the last 32 changes, and the event `Changed`

To add a graph to a node at runtime, set its component. To build one in code, give it a name with `App.RegisterGraph` and use that name in place of a file:

```csharp
App.RegisterGraph("door", new StateMachineGraph
{
    Machine = new()
    {
        States = [new("Closed"), new("Open") { Enter = [GraphPart.Of<PlaySound>(play => play.Sound = "Creak.wav")] }],
        Transitions = [new("Closed", "Open") { Event = "open" }, new("Open", "Closed") { After = 3 }],
    },
});
door.Components = (door.Components ?? new()) with { StateMachine = new() { Graph = "door" } };
App.GetStateMachine(door)!.Send("open");
```

An application without a project assembly, such as the Sandbox, names its own tasks with `App.RegisterLogic<OpenDoor>()`.

`samples/Sandbox/Scenes/ActorsScene.Guard.cs` is a complete example: a guard that patrols, chases and returns, and a beacon with a state machine that listens to it. Press **H** in the "actors" scene.

## When it runs

Graphs move in the fixed step, 60 times a second of game time, after the `FixedUpdate` of the scripts. The same input gives the same result at any frame rate. They stop with `App.Time.Scale` at 0 and go on when the node is hidden. A step allocates nothing once the graph runs, except that **Move to** makes a new path when its target has moved.

## Watch a graph while the game plays

Press **Play** with the Logic graph window open. It follows the selected object, or the one you choose in its list.

- The active state or the running nodes are green. Nodes that ended show whether they succeeded, failed or were broken off.
- The blackboard shows the values as they change. Edit one to try something. The change lasts until **Stop**.
- **Last changes** lists what happened, how long ago and why.
- **Send event** sends one of the events a state machine listens to. The buttons above the canvas stop, start and hold the graph.

To change the graph itself, stop the game first.

## Problems

The [Problems list](EDITOR.md) names what will not work, with the graph and the node: a task or condition whose class is missing, fields the class does not have, values the blackboard does not have or that have another type, states no transition leads to, and start values of a component that its graph does not declare. A node whose class is missing fails when it runs, and the rest of the graph goes on.

## From the command line

- `logic_nodes` lists, in `nodes`, the tasks and conditions of the engine and the project, with their fields.
- `logic_graph_read` returns a graph and its problems.
- `logic_graph_set` creates a file or changes parts of one. Nodes without positions are laid out.
- `component_set` with `stateMachine` or `behaviourTree` puts a graph on a node. In `values`, `null` removes one start value.

## Saves and rewind

A [Saveable](SAVES.md) component with **Logic graphs** on keeps the active states or running nodes, the blackboard, the times and the cooldowns. A graph that changed too much since the save starts from the beginning.

[Rewind](REWIND.md) does not turn graphs back: they stand still while the past is shown and go on from the present. A behaviour that implements `IRecordable` can record what matters and set it on the blackboard.

## In the browser

Everything works the same. The browser simulates no 3D bodies, so **Move to** moves a node with a Character the way the [web player](WEB.md) moves characters.
