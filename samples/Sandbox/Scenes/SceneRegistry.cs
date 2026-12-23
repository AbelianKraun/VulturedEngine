/// <summary>Every test scene, in menu and <c>--cycle-scenes</c> order. Add a new scene here.</summary>
internal static class SceneRegistry
{
    public static readonly Func<DemoScene>[] Factories =
    [
        () => new ShowcaseScene(),
        () => new MaterialsScene(),
        () => new SurfacesScene(),
        () => new LightingScene(),
        () => new ReflectionsScene(),
        () => new PostScene(),
        () => new AtmosphereScene(),
        () => new WeatherScene(),
        () => new WaterScene(),
        () => new TerrainScene(),
        () => new PhysicsScene(),
        () => new ActorsScene(),
        () => new VehiclesScene(),
        () => new AnimationScene(),
        () => new UiScene(),
        () => new AudioScene(),
        () => new SpritesScene(),
        () => new ScriptingScene(),
    ];

    /// <summary>Names and descriptions, read once from throwaway instances (constructors do no work).</summary>
    public static readonly (string Name, string Description)[] Entries =
        [.. Factories.Select(create => create()).Select(scene => (scene.Name, scene.Description))];

    public static int IndexOf(string name) => Array.FindIndex(Entries, e => e.Name == name);
}
