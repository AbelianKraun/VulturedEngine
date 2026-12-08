// Moves the C# behaviours of a Vultured project from the old top-level Scripts/ folder into Assets/Scripts/, keeping
// subfolders: Scripts/AI/Wander.cs becomes Assets/Scripts/AI/Wander.cs. Class names and the Scripts namespace do not
// change, so scenes keep their behaviour references. Inside a git repository tracked files move with git mv, so history
// follows; a tracked file someone already moved by hand gets the same staged rename. The emptied Scripts/ folder is
// removed. The generated Scripts.csproj compiles Assets/**/*.cs only, and paths under Scripts/ in the .slnx and in
// .vscode/*.json point into Assets/Scripts/. Nothing is committed.
//
// Each folder given is a project (it holds a .vulturedproj) or is searched for projects, skipping bin, obj, artifacts,
// Library, .git and .claude folders. A file already at its destination with the same bytes only loses its old copy;
// different bytes stop that project untouched. Running it twice changes nothing the second time.
//
//   dotnet run tools/migrate-scripts-to-assets.cs -- <folder> [<folder> ...]
using System.Diagnostics;
using System.Text.RegularExpressions;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run tools/migrate-scripts-to-assets.cs -- <folder> [<folder> ...]");
    return 1;
}

string[] skipped = ["bin", "obj", "artifacts", "Library", ".git", ".claude"];
var failed = false;
foreach (var folder in args)
{
    var root = Path.GetFullPath(folder);
    if (!Directory.Exists(root))
    {
        Console.Error.WriteLine($"{root}: no such folder");
        failed = true;
        continue;
    }
    var projects = Projects(root).ToArray();
    if (projects.Length == 0) Console.WriteLine($"{root}: no .vulturedproj found");
    foreach (var project in projects)
    {
        try { Migrate(project); }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{project}: {error.Message}");
            failed = true;
        }
    }
}
return failed ? 1 : 0;

IEnumerable<string> Projects(string folder)
{
    if (Directory.EnumerateFiles(folder, "*.vulturedproj").Any())
    {
        yield return folder;
        yield break;
    }
    foreach (var child in Directory.EnumerateDirectories(folder))
        if (!skipped.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase))
            foreach (var project in Projects(child)) yield return project;
}

void Migrate(string project)
{
    var scripts = Path.Combine(project, "Scripts");
    var target = Path.Combine(project, "Assets", "Scripts");
    var git = Git(project, "rev-parse", "--is-inside-work-tree").Ok;
    var tracked = git ? Git(project, "ls-files", "-z", "--", "Scripts").Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
        .Select(path => path[("Scripts/".Length)..]).ToHashSet(StringComparer.Ordinal) : [];
    int moved = 0, duplicates = 0, staged = 0;

    // A tracked file already moved by hand: stage the rename git mv would have staged.
    foreach (var file in tracked.Order(StringComparer.Ordinal))
        if (!File.Exists(Path.Combine(scripts, file)) && File.Exists(Path.Combine(target, file)))
        {
            Run(project, "rm", "-q", "--cached", "--ignore-unmatch", "--", "Scripts/" + file);
            Run(project, "add", "--", "Assets/Scripts/" + file);
            staged++;
        }

    if (Directory.Exists(scripts))
    {
        var files = Directory.EnumerateFiles(scripts, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(scripts, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        // Check every destination before moving anything, so a clash leaves the project as it was.
        foreach (var file in files)
        {
            var destination = Path.Combine(target, file);
            if (File.Exists(destination) && !File.ReadAllBytes(destination).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(scripts, file))))
                throw new IOException($"Assets/Scripts/{file} already exists with different contents; move Scripts/{file} by hand.");
        }
        foreach (var file in files)
        {
            var source = Path.Combine(scripts, file);
            var destination = Path.Combine(target, file);
            if (File.Exists(destination))
            {
                if (tracked.Contains(file)) Run(project, "rm", "-q", "--", "Scripts/" + file);
                else File.Delete(source);
                duplicates++;
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (tracked.Contains(file)) Run(project, "mv", "--", "Scripts/" + file, "Assets/Scripts/" + file);
            else File.Move(source, destination);
            moved++;
        }
        RemoveEmptyFolders(scripts);
    }

    var patched = new List<string>();
    var csproj = Path.Combine(project, "Scripts.csproj");
    if (File.Exists(csproj) && Patch(csproj, text => MovedPaths(CompileAssetsOnly(text)))) patched.Add("Scripts.csproj");
    foreach (var solution in Directory.EnumerateFiles(project, "*.slnx"))
        if (Patch(solution, MovedPaths)) patched.Add(Path.GetFileName(solution));
    var vscode = Path.Combine(project, ".vscode");
    if (Directory.Exists(vscode))
        foreach (var settings in Directory.EnumerateFiles(vscode, "*.json"))
            if (Patch(settings, MovedPaths)) patched.Add(".vscode/" + Path.GetFileName(settings));

    var left = Directory.Exists(scripts) ? " Scripts/ is not empty and stays." : "";
    Console.WriteLine($"{project}: {moved} moved{(git ? " (tracked files with git mv)" : "")}, {duplicates} duplicates removed, " +
        $"{staged} hand moves staged, patched [{string.Join(", ", patched)}].{left}");
}

static void RemoveEmptyFolders(string folder)
{
    foreach (var child in Directory.EnumerateDirectories(folder)) RemoveEmptyFolders(child);
    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
}

static bool Patch(string path, Func<string, string> change)
{
    var text = File.ReadAllText(path);
    var patched = change(text);
    if (patched == text) return false;
    File.WriteAllText(path, patched);
    return true;
}

// <Compile Include="Scripts/**/*.cs;Assets/**/*.cs" /> keeps only the Assets glob, which already covers Assets/Scripts.
static string CompileAssetsOnly(string csproj) => Regex.Replace(csproj, @"(<Compile\s+Include="")([^""]*)("")", match =>
{
    var globs = match.Groups[2].Value.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Where(glob => !Regex.IsMatch(glob, @"\AScripts[/\\]", RegexOptions.IgnoreCase)).ToList();
    if (!globs.Any(glob => glob.Replace('\\', '/').Equals("Assets/**/*.cs", StringComparison.OrdinalIgnoreCase)))
        globs.Insert(0, "Assets/**/*.cs");
    return match.Groups[1].Value + string.Join(";", globs) + match.Groups[3].Value;
});

// A project-relative path that starts with Scripts/, e.g. "Scripts/Rotate.cs" or ${workspaceFolder}/Scripts/. Assets/Scripts/
// and absolute paths that merely pass through a Scripts folder are left alone.
static string MovedPaths(string text) =>
    Regex.Replace(text, @"(?<=(?:\A|[""';>=]|\}[/\\]))Scripts(?=[/\\])", "Assets/Scripts");

static void Run(string directory, params string[] arguments)
{
    var result = Git(directory, arguments);
    if (!result.Ok) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {result.Output.Trim()}");
}

static (bool Ok, string Output) Git(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    try
    {
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode == 0, process.ExitCode == 0 ? output.Result : error + output.Result);
    }
    catch (System.ComponentModel.Win32Exception) { return (false, "git is not installed"); }
}
