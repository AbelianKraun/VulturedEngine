using System.Runtime.CompilerServices;

namespace Vultured.Tests;

/// <summary>
/// Gives the tests, and the games and editors they start, a folder of their own for saves, logs and the pipeline cache.
/// They would otherwise add to the ones of whoever runs them, and read a cache with the pipelines of everything drawn there.
/// </summary>
internal static class TestAppData
{
    [ModuleInitializer]
    internal static void Use() => Environment.SetEnvironmentVariable("VULTURED_LOCAL_APP_DATA", Path.Combine(AppContext.BaseDirectory, "AppData"));
}
