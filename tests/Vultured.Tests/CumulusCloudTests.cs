using System.Numerics;

namespace Vultured.Tests;

public sealed class CumulusCloudTests
{
    private sealed class CloudScript : Behaviour
    {
        public override void Start() => Scene.Lighting = Scene.Lighting with { CumulusClouds = true };
    }

    [Fact]
    public void Script_selects_and_serializes_cumulus_and_drops_the_old_cloud_history()
    {
        var scene = new Scene();
        var keyLight = DirectionalLight.None;
        var history = new CloudHistory();
        var camera = new Camera();
        var shape = new Vector4(0.5f, 1, 1500, 1500);
        Assert.False(FrameLighting.From(scene.Lighting, keyLight).CumulusClouds);
        _ = history.Prepare(Matrix4x4.Identity, camera, shape, Vector4.Zero, Vector4.Zero);
        Assert.Equal(1f, history.Prepare(Matrix4x4.Identity, camera, shape, Vector4.Zero, Vector4.Zero).Constants.PreviousCamera.W);

        using var scripts = new ScriptSession(scene, null!, null!, null);
        scripts.Add(scene.Root, new CloudScript());
        var saved = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.True(FrameLighting.From(saved.Lighting, keyLight).CumulusClouds);
        Assert.Equal(0f, history.Prepare(Matrix4x4.Identity, camera, shape, Vector4.UnitW, Vector4.Zero).Constants.PreviousCamera.W);
    }
}
