/// <summary>Every test scene, in menu and <c>--cycle-scenes</c> order. Add a new scene here.</summary>
internal static class SceneRegistry
{
    public static readonly Func<DemoScene>[] Factories =
    [
        () => new ShowcaseScene(),
        () => new MaterialsScene(),
        () => new SharedMaterialsScene(),
        () => new DecalsScene(),
        () => new AssetFormatsScene(),
        () => new CompressedTexturesScene(),
        () => new DisplacementScene(),
        () => new AdvancedMaterialsScene(),
        () => new CustomShadersScene(),
        () => new LightsScene(),
        () => new AreaLightsScene(),
        () => new ProjectorsScene(),
        () => new ShadowsScene(),
        () => new PointShadowsScene(),
        () => new RayTracingScene(),
        () => new EffectsScene(),
        () => new TerrainScene(),
        () => new GrassFieldScene(),
        () => new PhysicsScene(),
        () => new EcsScene(),
        () => new AudioUiScene(),
        () => new VideoScene(),
        () => new JointsScene(),
        () => new CollidersScene(),
        () => new QueriesScene(),
        () => new WebQueriesScene(),
        () => new SplinesScene(),
        () => new TrailsScene(),
        () => new AnimationScene(),
        () => new GuiScene(),
        () => new PaintingScene(),
        () => new SkinningScene(),
        () => new RagdollScene(),
        () => new SkyScene(),
        () => new FogScene(),
        () => new FogClearingScene(),
        () => new WaterScene(),
        () => new OceanScene(),
        () => new WaterShapesScene(),
        () => new Text3DScene(),
        () => new CamerasScene(),
        () => new MirrorsScene(),
        () => new ScreenSpaceScene(),
        () => new PostScene(),
        () => new CharacterScene(),
        () => new ClothScene(),
        () => new ToonScene(),
        () => new WeatherScene(),
        () => new ElectricArcsScene(),
        () => new ScriptingScene(),
        () => new EntitiesScene(),
        () => new RuntimeMeshesScene(),
        () => new AuthoredComponentsScene(),

        () => new SceneLoadingScene(),
        () => new VehiclesScene(),
        () => new BakingScene(),
    ];

    /// <summary>Names and descriptions, read once from throwaway instances (constructors do no work).</summary>
    public static readonly (string Name, string Description)[] Entries =
        [.. Factories.Select(create => create()).Select(scene => (scene.Name, scene.Description))];

    public static int IndexOf(string name) => Array.FindIndex(Entries, e => e.Name == name);
}
