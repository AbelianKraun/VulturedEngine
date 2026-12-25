using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>What the inspectors write, and how they name it.</summary>
public class InspectorEditingTests
{
    [Fact]
    public void Shadow_budgets_outside_their_range_are_refused()
    {
        var rendering = new Scene().Rendering;
        ScenePresentationEditing.ValidateRendering(rendering);

        foreach (var budget in new[] { -5, Renderer.MaxShadowedPointLights + 1 })
        {
            rendering.PointShadowBudget = budget;
            Assert.Contains("pointShadowBudget", Assert.ThrowsAny<ArgumentException>(() => ScenePresentationEditing.ValidateRendering(rendering)).Message);
        }
    }
}
