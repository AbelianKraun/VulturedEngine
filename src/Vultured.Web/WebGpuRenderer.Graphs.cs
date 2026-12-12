using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

// Surface graphs on WebGPU. The desktop compiles each graph to a GLSL surface function; the web mesh shader instead
// evaluates the graph's rows (SurfaceGraph.Pack) from one node table, so no graph needs a pipeline of its own.
internal sealed partial class WebGpuRenderer
{
    /// <summary>Each graph's rows, packed once per graph instance and checked as the desktop compile checks it.</summary>
    private static readonly ConditionalWeakTable<SurfaceGraph, Vector4[]?> PackedGraphs = [];
    /// <summary>The frame's node table; its first two rows are an empty header, so row 0 means "no graph".</summary>
    private static readonly List<Vector4> GraphRows = [default, default];
    private static readonly Dictionary<SurfaceGraph, int> GraphStarts = new(ReferenceEqualityComparer.Instance);
    private static Vector4[] _uploadedGraphRows = [];
    private static bool _warnedGraph;

    /// <summary>
    /// The row of <paramref name="graph"/>'s header in this frame's node table, in rows of two vectors as the shader reads
    /// them, adding it on first use; 0 for none or for a graph the desktop would reject, which then draws its base surface.
    /// </summary>
    private static int GraphRow(SurfaceGraph? graph)
    {
        if (graph is null) return 0;
        if (GraphStarts.TryGetValue(graph, out var start)) return start;
        var rows = PackedGraphs.GetValue(graph, Pack);
        if (rows is null) return GraphStarts[graph] = 0;
        start = GraphRows.Count / 2;
        GraphRows.AddRange(rows);
        return GraphStarts[graph] = start;

        static Vector4[]? Pack(SurfaceGraph graph)
        {
            try { return graph.Pack(); }
            catch (ArgumentException error)
            {
                if (!_warnedGraph) Log.Warning($"A surface graph draws its base surface: {error.Message}");
                _warnedGraph = true;
                return null;
            }
        }
    }

    /// <summary>Sends the frame's node table when it differs from the one on the GPU, then starts the next frame's.</summary>
    private static void SubmitGraphs()
    {
        var rows = CollectionsMarshal.AsSpan(GraphRows);
        if (!rows.SequenceEqual(_uploadedGraphRows))
        {
            _uploadedGraphRows = rows.ToArray();
            SurfaceGraphs(MemoryMarshal.AsBytes(rows).ToArray());
        }
        GraphRows.RemoveRange(2, GraphRows.Count - 2);
        GraphStarts.Clear();
    }

    /// <summary>The device was replaced: its node table is gone with it.</summary>
    private static void ForgetGraphs() => _uploadedGraphRows = [];

    [JSImport("surfaceGraphs", "vulturedWeb")]
    private static partial void SurfaceGraphs(byte[] rows);
}
