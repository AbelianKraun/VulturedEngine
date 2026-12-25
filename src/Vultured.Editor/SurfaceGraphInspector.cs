using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly string[] SurfaceOperators = Enum.GetNames<SurfaceOperator>();

    private static void DrawSurfaceGraph(JsonObject material)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, "Surface graph")) return;
        var graph = material["graph"]?.Deserialize<SurfaceGraph>(Workspace.Json);
        if (graph is null)
        {
            if (EditorWidgets.Action("Create graph"))
                Save(new([new(SurfaceOperator.Checker, Vector3.One, Factor: 8)], Color: 0));
        }
        else
        {
            var nodes = graph.Nodes.ToArray();
            for (var index = 0; index < nodes.Length; index++)
            {
                ImGui.PushID(index);
                var (operation, value, a, b, factor) = nodes[index];
                var type = (int)operation;
                ImGui.Combo($"Node {index + 1}", ref type, SurfaceOperators, SurfaceOperators.Length);
                operation = (SurfaceOperator)type;
                if (operation == SurfaceOperator.Constant) EditorWidgets.ColorEdit3("Value", ref value);
                if (operation is SurfaceOperator.Multiply or SurfaceOperator.Blend)
                {
                    EditInput("First input", ref a, index);
                    EditInput("Second input", ref b, index);
                }
                if (operation == SurfaceOperator.Blend) EditorWidgets.DragFloat("Blend", ref factor, 0.01f, 0, 1);
                if (operation == SurfaceOperator.Checker) EditorWidgets.DragFloat("Tiles", ref factor, 0.1f, 1, 200);
                nodes[index] = new(operation, value, a, b, factor);
                ImGui.PopID();
            }
            if (nodes.Length < 64 && EditorWidgets.Action("Add node"))
                nodes = [.. nodes, new(SurfaceOperator.Constant, Vector3.One)];
            if (nodes.Length > 0 && EditorWidgets.Action("Remove last node", EditorTone.Danger))
                nodes = nodes[..^1];
            var color = graph.Color < nodes.Length ? graph.Color : -1;
            var roughness = graph.Roughness < nodes.Length ? graph.Roughness : -1;
            EditInput("Base color output", ref color, nodes.Length);
            EditInput("Roughness output", ref roughness, nodes.Length);
            var revised = new SurfaceGraph(nodes, color, roughness);
            if (color != graph.Color || roughness != graph.Roughness || !nodes.SequenceEqual(graph.Nodes)) Save(revised);
            try { _ = revised.Compile(); }
            catch (ArgumentException error) { EditorWidgets.WrappedText(error.Message); }
            if (EditorWidgets.Action("Remove graph", EditorTone.Danger)) material.Remove("graph");
        }
        ImGui.TreePop();

        void Save(SurfaceGraph value) => material["graph"] = JsonSerializer.SerializeToNode(value, Workspace.Json);

        static void EditInput(string label, ref int selected, int count)
        {
            var names = Enumerable.Range(1, count).Select(i => $"Node {i}").Prepend("None").ToArray();
            var choice = selected + 1;
            if (ImGui.Combo(label, ref choice, names, names.Length)) selected = choice - 1;
        }
    }
}
