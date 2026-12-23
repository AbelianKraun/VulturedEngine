using Vultured;

/// <summary>
/// Lists its node in the editor's Problems panel while it is below <see cref="Floor"/>, where physics lost it, and takes the
/// problem back when the node returns. A click in the panel selects the node; outside the editor the problem is a log line.
/// </summary>
internal sealed class FallWatch : Behaviour
{
    public float Floor = -5;

    private ReportedProblem? _problem;

    public override void Update(Time time)
    {
        var depth = Floor - Node.WorldMatrix.Translation.Y;
        if (depth <= 0)
        {
            _problem?.Clear();
            _problem = null;
            return;
        }
        _problem ??= App.Problems.Report("Fell out of the scene.", Node, LogLevel.Error);
        _problem.Message = FormattableString.Invariant($"Fell out of the scene, {depth:F0} m below the floor.");
    }
}
