using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vultured.Editor;

internal static class PlayerPublish
{
    public const string WebRid = "browser-wasm";
    public static readonly string[] Rids = ["win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64", WebRid];
    public static string DefaultRid => RuntimeInformation.RuntimeIdentifier;
    public static string Executable(string rid) => rid.StartsWith("win-", StringComparison.Ordinal) ? "Vultured.Player.exe" : "Vultured.Player";

    public static async Task Run(string output, string intermediate, string rid, string configuration, string branding,
        CancellationToken token, string? webScripts = null, string? webRegistry = null, bool shaderCompiler = true)
    {
        var web = rid == WebRid;
        var project = FindProject(web ? "Vultured.Web" : "Vultured.Player", web ? "VULTURED_WEB_PROJECT" : "VULTURED_PLAYER_PROJECT");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "publish", project, "--nologo", "-c", configuration,
                     "--artifacts-path", intermediate, "--disable-build-servers", "-m:1" })
            start.ArgumentList.Add(argument);
        string expected;
        if (web)
        {
            start.Environment["WebScriptSources"] = webScripts!;
            start.Environment["WebBehaviourRegistry"] = webRegistry!;
            start.ArgumentList.Add("-warnaserror");
            start.Environment["WebSiteOutput"] = output;
            start.ArgumentList.Add("-p:RestoreSources=" + Path.GetDirectoryName(project));
            expected = "index.html";
        }
        else
        {
            foreach (var argument in new[] { "-r", rid,
                     "--self-contained", "false", "-o", output,
                     "-p:VulturedDistribution=true", "-p:UseAppHost=true" })
                start.ArgumentList.Add(argument);
            if (!shaderCompiler) start.ArgumentList.Add("-p:VulturedShaderCompiler=false");
            start.Environment["VulturedPlayerBranding"] = branding;
            expected = Executable(rid);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet publish.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }

        var diagnostics = (await stdout) + (await stderr);
        if (process.ExitCode != 0 || !File.Exists(Path.Combine(output, expected)))
        {
            var requirement = web ? "Install the local wasm-tools and wasm-experimental workloads."
                : "Install the target apphost pack in the local SDK or NuGet cache.";
            throw new InvalidOperationException($"Could not publish {Path.GetFileNameWithoutExtension(project)} for {rid}. {requirement}{Environment.NewLine}{diagnostics}");
        }
    }

    private static string FindProject(string name, string environment)
    {
        if (Environment.GetEnvironmentVariable(environment) is { Length: > 0 } path)
            return Path.GetFullPath(path);
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", name, name + ".csproj");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"Set {environment} to the path of {name}.csproj.");
    }
}
