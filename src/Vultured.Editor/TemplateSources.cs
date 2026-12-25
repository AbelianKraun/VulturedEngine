using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>Where a template lives in a Git repository.</summary>
/// <param name="Address">An https URL, or the full path of a repository on this computer.</param>
/// <param name="Reference">A branch, a tag or a whole commit hash; null for the default branch.</param>
/// <param name="Folder">The template's folder in the repository, with '/' separators; null for its root.</param>
internal sealed partial record TemplateSource(string Address, string? Reference = null, string? Folder = null)
{
    /// <summary>Whether the reference is a commit, which never changes.</summary>
    [JsonIgnore] public bool IsPinned => Reference is { } reference && Commit().IsMatch(reference);

    /// <summary>What the user must know before the scripts of a project made from this source are compiled.</summary>
    [JsonIgnore] public string Notice => $"The C# scripts of this project come from {Address} and are untrusted code. The editor compiles and loads them "
        + "when it opens the project, and they run with your permissions in Play and in tests. Create it only if you trust the source.";

    /// <summary>Checks what the user typed. Nothing is read from the repository yet.</summary>
    public static TemplateSource At(string address, string? reference = null, string? folder = null)
    {
        address = address.Trim().Trim('"');
        reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (reference is not null && (reference[0] is '-' or '+' || reference.Contains("..") || reference.Any(c => c <= ' ' || "~^:?*[\\\x7f".Contains(c))))
            throw new ArgumentException($"'{reference}' is not a branch, a tag or a commit.");
        return new(IsUrl(address) ? CheckUrl(address) : LocalPath(address), reference, CheckFolder(folder));
    }

    /// <summary>Whether <paramref name="address"/> is written as an address of a remote repository, supported or not.</summary>
    public static bool IsUrl(string address) => address.Contains("://") || RemoteShell().IsMatch(address);

    /// <summary>Whether <paramref name="path"/> is a working copy or a bare repository.</summary>
    public static bool IsRepository(string path) =>
        Path.Exists(Path.Combine(path, ".git")) || File.Exists(Path.Combine(path, "HEAD")) && Directory.Exists(Path.Combine(path, "objects"));

    private static string CheckUrl(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.Host.Length == 0 || address.Any(char.IsWhiteSpace))
            throw new ArgumentException("Use an https address such as https://github.com/owner/repository, or the path of a repository on this computer.");
        if (url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0)
            throw new ArgumentException("Use the plain address of the repository, without a user name, a password or parameters. Git's credential helper signs in when that is needed.");
        return address.TrimEnd('/');
    }

    private static string LocalPath(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(address));
        if (!Directory.Exists(path)) throw new ArgumentException($"There is no folder '{path}'. Use an https address or the path of a repository on this computer.");
        return IsRepository(path) ? path : throw new ArgumentException($"'{path}' is not a Git repository.");
    }

    private static string? CheckFolder(string? folder)
    {
        folder = folder?.Trim().Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(folder)) return null;
        return TemplateTree.Problem(folder) is null ? folder
            : throw new ArgumentException($"'{folder}' is not a folder of the repository. Write it like templates/puzzle.");
    }

    // git@host:path, and the transport::address form that can start programs.
    [GeneratedRegex(@"\A(?:[^/\\]+@[^/\\:]+:|[A-Za-z][\w+.-]+::)")]
    private static partial Regex RemoteShell();

    [GeneratedRegex(@"\A(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})\z")]
    private static partial Regex Commit();
}

/// <summary>A failure to read a template source, with a message for the user.</summary>
/// <param name="offline">Whether Git or the network was missing, so a copy read earlier can still serve.</param>
internal sealed class TemplateSourceException(string message, bool offline = false) : IOException(message)
{
    public bool Offline => offline;
}

/// <summary>How much a template may bring.</summary>
internal sealed record TemplateLimits(long Bytes = 2L * 1024 * 1024 * 1024, int Files = 20_000)
{
    public static string Format(long bytes) => FormattableString.Invariant($"{bytes / (1024.0 * 1024):#,0.#} MB");
}

/// <summary>The files of a template as Git lists them, checked before any of them is written.</summary>
internal static partial class TemplateTree
{
    /// <param name="listing">The output of <c>git ls-tree -r -z</c>.</param>
    /// <returns>The paths of the submodules, which are left out, and the objects that hold the files.</returns>
    public static (string[] Submodules, string[] Objects) Check(string listing, TemplateLimits limits)
    {
        var entries = listing.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(Entry.Parse).ToArray();
        if (!entries.Any(entry => entry.Path == ProjectTemplates.ManifestFile)) throw new TemplateSourceException(MissingManifest(entries));
        if (entries.FirstOrDefault(entry => entry.Mode == "120000") is { } link)
            throw new TemplateSourceException($"The template contains the symbolic link '{link.Path}'. A template cannot have links, since they can point outside the project.");
        foreach (var entry in entries)
            if (Problem(entry.Path) is { } problem) throw new TemplateSourceException($"The template contains the path '{entry.Path}', which {problem}.");
        if (Clash(entries.Select(entry => entry.Path)) is var (one, other))
            throw new TemplateSourceException($"The template contains '{one}' and '{other}', which are the same file on Windows and macOS.");
        if (entries.Length > limits.Files) throw new TemplateSourceException(FormattableString.Invariant($"The template has {entries.Length:N0} files. The limit is {limits.Files:N0}."));
        var submodules = entries.ToLookup(entry => entry.Mode == "160000");
        return ([.. submodules[true].Select(entry => entry.Path)], [.. submodules[false].Select(entry => entry.Object).Distinct()]);
    }

    /// <summary>Two files or folders whose paths differ only in upper and lower case, or null.</summary>
    private static (string, string)? Clash(IEnumerable<string> paths)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
            for (var end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
            {
                var part = path[..end];
                if (known.TryAdd(part, part)) continue;
                if (known[part] != part) return (known[part], part);
                // The folders above were seen with this one.
                break;
            }
        return null;
    }

    /// <summary>Why a relative path with '/' separators must not be written on some computer, or null when it is safe.</summary>
    public static string? Problem(string path)
    {
        foreach (var part in path.Split('/'))
        {
            if (part is "" or "." or "..") return "leads outside its folder";
            if (part.Equals(".git", StringComparison.OrdinalIgnoreCase)) return "belongs to Git itself";
            if (part.Any(c => c < ' ' || "\\:*?\"<>|".Contains(c)) || part[^1] is '.' or ' ' || Device().IsMatch(part)) return "is not a valid file name on every system";
        }
        return null;
    }

    private static string MissingManifest(Entry[] entries)
    {
        var folders = entries.Where(entry => entry.Path.EndsWith("/" + ProjectTemplates.ManifestFile, StringComparison.Ordinal))
            .Select(entry => entry.Path[..^(ProjectTemplates.ManifestFile.Length + 1)]).Take(10).ToArray();
        return $"There is no {ProjectTemplates.ManifestFile} in the chosen folder of the repository, so it is not a Vultured template."
            + (folders.Length == 0 ? "" : $" Set the subfolder to one of these: {string.Join(", ", folders)}.");
    }

    private sealed record Entry(string Mode, string Object, string Path)
    {
        // <mode> <type> <object>\t<path>
        public static Entry Parse(string line)
        {
            var tab = line.IndexOf('\t');
            var fields = line[..tab].Split(' ');
            return new(fields[0], fields[2], line[(tab + 1)..]);
        }
    }

    [GeneratedRegex(@"\A(?:con|prn|aux|nul|com\d|lpt\d)(?:\.|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex Device();
}

/// <summary>A template source as last read from its repository, kept to work offline.</summary>
/// <param name="Commit">The commit of the files.</param>
internal sealed record TemplateCheckout(TemplateSource Source, string Commit, DateTimeOffset Fetched)
{
    internal const string Content = "content";

    [JsonIgnore] public string Directory { get; init; } = "";
    [JsonIgnore] public string Id => Path.GetFileName(Directory);
    [JsonIgnore] public string TemplateFolder => Path.Combine(Directory, Content, Source.Folder ?? "");
}

/// <summary>
/// The Git repositories that the user takes templates from. Each has a folder in <paramref name="root"/> with its files and
/// a <c>source.json</c>, so the remembered sources are exactly those that also work offline.
/// </summary>
internal sealed partial class TemplateSources(string root)
{
    private const string RecordFile = "source.json";
    /// <summary>As many object names as fit in a command line of Windows.</summary>
    private const int ObjectsPerFetch = 500;

    public TemplateLimits Limits { get; init; } = new();

    /// <summary>The Git program.</summary>
    public string Git { get; init; } = "git";

    public TemplateCheckout[] List()
    {
        if (!Directory.Exists(root)) return [];
        var found = new List<TemplateCheckout>();
        foreach (var folder in Directory.EnumerateDirectories(root).Where(folder => Path.GetFileName(folder)[0] != '.'))
        {
            try
            {
                if (JsonSerializer.Deserialize<TemplateCheckout>(Workspace.Read(Path.Combine(folder, RecordFile)), Workspace.Json) is { Source.Address: not null } checkout)
                    found.Add(checkout with { Directory = folder });
            }
            catch (Exception error) when (ProjectTemplates.IsExpected(error)) { Log.Warning($"Template source '{folder}' is left out. {error.Message}"); }
        }
        return [.. found.OrderBy(item => item.Source.Address, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Id, StringComparer.Ordinal)];
    }

    public TemplateCheckout Find(string id) => List().FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"There is no template source '{id}'. Known: {string.Join(", ", List().Select(item => item.Id))}.");

    /// <summary>Forgets a source and deletes its files. Projects made from it stay.</summary>
    public void Remove(string id) => Delete(Find(id).Directory);

    /// <summary>
    /// The latest files of <paramref name="source"/>, or the ones read earlier when they are of a fixed commit or when Git
    /// or the network is missing.
    /// </summary>
    public async Task<TemplateCheckout> Open(TemplateSource source, CancellationToken token)
    {
        var cached = List().FirstOrDefault(item => item.Source == source);
        if (cached is not null && source.IsPinned) return cached;
        try { return await Fetch(source, token); }
        catch (TemplateSourceException error) when (error.Offline && cached is not null)
        {
            Log.Warning($"{error.Message} Using the copy of {cached.Fetched.ToLocalTime():g}.");
            return cached;
        }
    }

    /// <summary>Reads the source again and remembers it. The copy read earlier stays when anything fails.</summary>
    public async Task<TemplateCheckout> Fetch(TemplateSource source, CancellationToken token)
    {
        Directory.CreateDirectory(root);
        // What an editor that was closed halfway left behind.
        foreach (var old in new DirectoryInfo(root).EnumerateDirectories(".*").Where(old => old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) Delete(old.FullName);

        var staging = Path.Combine(root, ".fetch-" + Guid.NewGuid().ToString("N"));
        var content = Path.Combine(staging, TemplateCheckout.Content);
        var repository = Path.Combine(staging, "repository");
        Directory.CreateDirectory(content);
        try
        {
            Read(await Run(Limits.Bytes, "init", "--quiet", "--template="));
            var fetched = await Run(Limits.Bytes, "fetch", "--quiet", "--depth=1", "--no-tags", "--no-recurse-submodules",
                // Only the names at first: they are checked before any file arrives, and a subfolder of a large repository
                // needs only its own files. A server without filters sends them all.
                "--filter=blob:none", "--", "origin", source.Reference ?? "HEAD");
            if (fetched.ExitCode != 0) throw Explain(source, fetched.Error);
            var commit = Read(await Run(Limits.Bytes, "rev-parse", "--verify", "FETCH_HEAD^{commit}")).Trim();

            var listing = await Run(Limits.Bytes, "ls-tree", "-r", "-z", source.Folder is { } folder ? $"{commit}:{folder}" : commit);
            if (listing.ExitCode != 0) throw new TemplateSourceException($"There is no folder '{source.Folder}' in {source.Address}.");
            var (submodules, objects) = TemplateTree.Check(listing.Output, Limits);
            foreach (var submodule in submodules)
                Log.Warning($"The template's submodule '{submodule}' is left out. Add it to the project yourself if you need it.");

            // Without this, the checkout asks for each file on its own. It still does where a server refuses the list.
            foreach (var some in objects.Chunk(ObjectsPerFetch))
                await Run(Limits.Bytes, ["fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--filter=blob:none", "--", "origin", .. some]);

            // Only the names that were checked go into the index, so what else the repository holds does not matter.
            if (source.Folder is { } only)
            {
                Read(await Run(Limits.Bytes, "read-tree", $"--prefix={only}/", $"{commit}:{only}"));
                // The .gitattributes above the subfolder count too.
                string[] above = [.. Enumerable.Range(0, only.Split('/').Length).Select(depth => string.Join('/', only.Split('/').Take(depth).Append(".gitattributes")))];
                foreach (var line in Read(await Run(Limits.Bytes, ["ls-tree", "-z", commit, "--", .. above])).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                    if (line.Split(' ', '\t') is ["100644" or "100755", "blob", var blob, var path])
                        Read(await Run(Limits.Bytes, "update-index", "--add", "--cacheinfo", $"100644,{blob},{path}"));
            }
            else Read(await Run(Limits.Bytes, "read-tree", commit));
            // Files in Git LFS arrive only now, once in its store and once in the checkout.
            var checkout = await Run(SizeOf(staging) + 2 * Limits.Bytes, "checkout", "--quiet", "--", source.Folder ?? ".");
            if (checkout.ExitCode != 0) throw Explain(source, checkout.Error);
            if (SizeOf(content) > Limits.Bytes) throw TooLarge();

            var result = new TemplateCheckout(source, commit, DateTimeOffset.UtcNow) { Directory = Path.Combine(root, IdOf(source)) };
            try { ProjectTemplates.Read((result with { Directory = staging }).TemplateFolder); }
            catch (Exception error) when (ProjectTemplates.IsExpected(error)) { throw new TemplateSourceException($"{source.Address} does not hold a usable template. {error.Message}"); }
            Delete(repository);
            Workspace.Write(Path.Combine(staging, RecordFile), JsonSerializer.Serialize(result, Workspace.Json));
            Replace(result.Directory, staging);
            return result;
        }
        finally { Delete(staging); }

        async Task<GitRepository.Result> Run(long limit, params string[] command)
        {
            string[] options =
            [
                "--git-dir=" + repository, "--work-tree=" + content,
                // Nothing of the repository runs, and it cannot make Git use another transport. The user's own settings may
                // turn an https address into an ssh one.
                "-c", "core.hooksPath=" + Path.Combine(staging, "no-hooks"), "-c", "submodule.recurse=false",
                "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "-c", "protocol.ssh.allow=always", "-c", "protocol.file.allow=always",
                "-c", "core.protectNTFS=true", "-c", "core.protectHFS=true", "-c", "core.symlinks=false",
                "-c", "core.autocrlf=false", "-c", "core.longpaths=true", "-c", "gc.auto=0", "-c", "maintenance.auto=false",
                "-c", "http.lowSpeedLimit=1000", "-c", "http.lowSpeedTime=30",
                "-c", "remote.origin.url=" + source.Address,
            ];
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var running = Start();
            var tooLarge = false;
            while (!tooLarge && await Task.WhenAny(running, Task.Delay(500, CancellationToken.None)) != running)
                if (tooLarge = SizeOf(staging) > limit) stop.Cancel();
            try { return await running; }
            catch (OperationCanceledException) when (tooLarge) { throw TooLarge(); }

            async Task<GitRepository.Result> Start()
            {
                try { return await GitRepository.Run(content, [.. options, .. command], stop.Token, executable: Git); }
                catch (InvalidOperationException) { throw new TemplateSourceException("Git was not found on PATH. Install it from https://git-scm.com to use templates from a repository.", offline: true); }
            }
        }

        static string Read(GitRepository.Result result) => result.ExitCode == 0 ? result.Output
            : throw new TemplateSourceException($"Git could not prepare the files of the template. {Reason(result.Error)}");

        TemplateSourceException TooLarge() => new($"{source.Address} is too large. The limit for a template is {TemplateLimits.Format(Limits.Bytes)}.");
    }

    /// <summary>Says what went wrong in <paramref name="error"/>, the output of a Git command that asked the repository for something.</summary>
    internal static TemplateSourceException Explain(TemplateSource source, string error)
    {
        if (Has("could not read Username", "could not read Password", "Authentication failed", "Permission denied", "error: 401", "error: 403"))
            return new($"{source.Address} needs a sign-in, or does not exist. The editor never asks for a password: sign in with Git's credential helper, for example by running 'git ls-remote {source.Address}' in a terminal, and try again.");
        if (Has("couldn't find remote ref", "not our ref", "no such remote ref"))
            return new(source.Reference is not { } reference ? $"{source.Address} is empty."
                : $"{source.Address} has no branch, tag or commit '{reference}'." + (ShortCommit().IsMatch(reference) ? " Write a commit with all its digits." : ""));
        if (Has("Could not resolve host", "Failed to connect", "Could not connect", "Couldn't connect", "timed out", "Operation too slow", "Connection was reset", "Network is unreachable"))
            return new($"Could not reach {source.Address}. Check the address and the connection.", offline: true);
        if (Has("not found", "does not appear to be a git repository", "not valid: is this a git repository", "error: 404"))
            return new($"There is no Git repository at {source.Address}.");
        return new($"Git could not read {source.Address}. {Reason(error)}");

        bool Has(params string[] texts) => texts.Any(text => error.Contains(text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The line of Git's output that says why it stopped, without a user name or token that its settings put in an address.</summary>
    private static string Reason(string error)
    {
        var lines = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return UserInfo().Replace(lines.FirstOrDefault(line => line.StartsWith("fatal: ", StringComparison.Ordinal)) ?? lines.LastOrDefault() ?? "", "://");
    }

    /// <summary>A readable folder name that differs for every address, reference and subfolder.</summary>
    private static string IdOf(TemplateSource source)
    {
        var name = (source.Folder ?? source.Address).Split('/', '\\')[^1];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{source.Address}\n{source.Reference}\n{source.Folder}"));
        return $"{Workspace.ProjectStem(name).ToLowerInvariant()}-{Convert.ToHexStringLower(hash)[..8]}";
    }

    private void Replace(string target, string staging)
    {
        var old = Path.Combine(root, ".old-" + Guid.NewGuid().ToString("N"));
        var replaces = Directory.Exists(target);
        if (replaces) Directory.Move(target, old);
        try { Directory.Move(staging, target); }
        catch when (replaces)
        {
            Directory.Move(old, target);
            throw;
        }
        Delete(old);
    }

    private static long SizeOf(string folder)
    {
        long size = 0;
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) size += file.Length;
        }
        // Git renames and deletes its files meanwhile. The next look counts them.
        catch (IOException) { }
        return size;
    }

    /// <summary>Deletes a folder with Git's read-only files.</summary>
    private static void Delete(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Where(file => file.IsReadOnly)) file.IsReadOnly = false;
        Directory.Delete(folder, recursive: true);
    }

    [GeneratedRegex(@"\A[0-9a-fA-F]{7,39}\z")]
    private static partial Regex ShortCommit();

    [GeneratedRegex(@"://[^/@\s]+@")]
    private static partial Regex UserInfo();
}
