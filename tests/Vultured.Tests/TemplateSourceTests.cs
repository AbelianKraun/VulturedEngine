using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Templates from Git, read from a bare repository on disk.</summary>
public sealed class TemplateSourceTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-git-templates-");
    private string Work => At("work");
    private string Remote => At("remote.git");

    private static CancellationToken Token => CancellationToken.None;

    private static string Shipped => Path.Combine(AppContext.BaseDirectory, "Templates");

    private ProjectTemplates Templates(TemplateLimits? limits = null, string git = "git") =>
        new(Shipped, At("user")) { Sources = new(At("sources")) { Limits = limits ?? new(), Git = git } };

    /// <summary>A repository with a template in <c>kits/walk</c> and nothing but a text at its root.</summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Work);
        Directory.CreateDirectory(Remote);
        await Git(Remote, "init", "--quiet", "--bare", "--initial-branch=main");
        await Git(Work, "init", "--quiet", "--initial-branch=main");
        await Git(Work, "config", "user.name", "Vultured Tests");
        await Git(Work, "config", "user.email", "vultured-tests@example.invalid");
        await Git(Work, "config", "commit.gpgsign", "false");
        await Git(Work, "config", "core.autocrlf", "false");
        await Git(Work, "config", "core.hooksPath", At("no-hooks"));
        File.WriteAllText(Path.Combine(Work, "README.md"), "Kits");
        Copy(Path.Combine(Shipped, "third-person-character"), Path.Combine(Work, "kits", "walk"));
        Write("kits/walk/Docs/version.txt", "one");
        await Commit("One");
        await Git(Work, "tag", "v1");
        await Push();
    }

    public Task DisposeAsync()
    {
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task AProjectFromARepositoryIsRenamedLikeOneFromAShippedTemplate()
    {
        var templates = Templates();
        var (project, source) = await templates.Create(Remote, null, @"kits\walk\", At("game"), "Space race", Token);

        Assert.Equal("Space race", project.Settings.Name);
        Assert.Equal("SpaceRace", project.Settings.ScriptNamespace);
        Assert.False(File.Exists(Path.Combine(project.PathOnDisk, "template.json")));
        Assert.False(Path.Exists(Path.Combine(project.PathOnDisk, ".git")));
        Assert.NotEqual(Id(Path.Combine(Work, "kits/walk")), Id(project.PathOnDisk));
        Assert.Empty(new ProjectAssets(project.Assets).MissingReferences());
        Assert.Contains("untrusted", source!.Notice);
        Assert.Contains(Remote, source.Notice);

        // It is remembered, and its card creates projects without Git.
        var card = Templates(git: "no-such-git").List().Single(template => template.Checkout is not null);
        Assert.StartsWith("walk-", card.Id);
        var (again, known) = await Templates(git: "no-such-git").Create(card.Id, null, null, At("again"), "Again", Token);
        Assert.Equal("Again", again.Settings.Name);
        Assert.Equal(source, known);

        var (shipped, none) = await templates.Create("empty", null, null, At("shipped"), "Shipped", Token);
        Assert.Equal("Shipped", shipped.Settings.Name);
        Assert.Null(none);

        static string Id(string folder) => (string)JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "Assets/Mannequin.gltf.meta")))!["guid"]!;
    }

    [Fact]
    public async Task ABranchATagAndACommitGiveTheirOwnFiles()
    {
        var first = (await Git(Work, "rev-parse", "HEAD")).Trim();
        Write("kits/walk/Docs/version.txt", "two");
        await Commit("Two");
        await Git(Work, "checkout", "--quiet", "-b", "next");
        Write("kits/walk/Docs/version.txt", "three");
        await Commit("Three");
        await Push();
        var sources = Templates().Sources;

        Assert.Equal("two", await Version(null));
        Assert.Equal("one", await Version("v1"));
        Assert.Equal("three", await Version("next"));
        Assert.Equal("one", await Version(first));
        Assert.Equal(4, sources.List().Length);
        Assert.Contains("'missing'", (await Refused(Source("missing"))).Message);
        Assert.Contains("all its digits", (await Refused(Source(first[..10]))).Message);

        async Task<string> Version(string? reference) =>
            File.ReadAllText(Path.Combine((await sources.Fetch(Source(reference), Token)).TemplateFolder, "Docs/version.txt"));
    }

    [Fact]
    public async Task ASourceIsRefreshedUsedOfflineAndRemoved()
    {
        var sources = Templates().Sources;
        var first = await sources.Fetch(Source(), Token);
        Write("kits/walk/Docs/version.txt", "two");
        await Commit("Two");
        await Push();

        Assert.Equal(first.Commit, (await Templates(git: "no-such-git").Sources.Open(Source(), Token)).Commit);
        Assert.Contains("Git was not found", (await Assert.ThrowsAsync<TemplateSourceException>(
            () => Templates(git: "no-such-git").Sources.Open(Source("v1"), Token))).Message);

        var second = await sources.Open(Source(), Token);
        Assert.NotEqual(first.Commit, second.Commit);
        Assert.Equal("two", File.ReadAllText(Path.Combine(Assert.Single(sources.List()).TemplateFolder, "Docs/version.txt")));

        // A failed refresh leaves the copy and nothing else.
        File.Delete(Path.Combine(Work, "kits/walk/template.json"));
        await Commit("Broken");
        await Push();
        await Refused(Source());
        Assert.Equal(second, Assert.Single(sources.List()));
        Assert.Single(Directory.GetDirectories(At("sources")));

        Assert.Throws<ArgumentException>(() => sources.Remove("../work"));
        sources.Remove(second.Id);
        Assert.Empty(sources.List());
        Assert.Empty(Directory.GetDirectories(At("sources")));
    }

    [Fact]
    public async Task ARepositoryWithoutAUsableTemplateSaysWhatIsMissing()
    {
        Assert.Contains("kits/walk", (await Refused(TemplateSource.At(Remote))).Message);
        Assert.Contains("no folder 'kits/run'", (await Refused(TemplateSource.At(Remote, null, "kits/run"))).Message);

        Write("kits/walk/template.json", "{ broken");
        await Commit("Broken manifest");
        await Push();
        Assert.Contains("usable template", (await Refused(Source())).Message);

        Write("kits/walk/template.json", """{"name":"Walk","version":1}""");
        File.Delete(Directory.GetFiles(Path.Combine(Work, "kits/walk"), "*.vulturedproj").Single());
        await Commit("No project");
        await Push();
        Assert.Contains(".vulturedproj", (await Refused(Source())).Message);
        Assert.Empty(Directory.GetDirectories(At("sources")));
    }

    [Theory]
    [InlineData("..", "leads outside")]
    [InlineData("a\\..\\..\\b", "not a valid file name")]
    [InlineData("C:evil", "not a valid file name")]
    public async Task APathThatLeavesTheProjectIsRefusedBeforeAnythingIsWritten(string name, string problem)
    {
        // Git itself refuses to add such a name, so the tree is made by hand.
        var manifest = await Blob("""{"name":"Evil","version":1}""");
        var folder = name == ".." ? await Tree($"100644 blob {manifest}\tevil.txt") : null;
        var root = await Tree($"100644 blob {manifest}\ttemplate.json", folder is null ? $"100644 blob {manifest}\t{name}" : $"040000 tree {folder}\t{name}");
        var commit = (await Git(Work, "commit-tree", root, "-m", "Evil")).Trim();
        await Git(Work, "push", "--quiet", Remote, commit + ":refs/heads/crafted");

        Assert.Contains(problem, (await Refused(TemplateSource.At(Remote, "crafted"))).Message);
        Assert.Empty(Directory.GetDirectories(At("sources")));
        Assert.Empty(_root.GetFiles("*evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ALinkIsRefusedAndASubmoduleIsLeftOut()
    {
        var head = (await Git(Work, "rev-parse", "HEAD")).Trim();
        await Git(Work, "update-index", "--add", "--cacheinfo", $"160000,{head},kits/walk/Assets/Other");
        await Git(Work, "commit", "--quiet", "-m", "Submodule");
        await Push();
        var folder = (await Templates().Sources.Fetch(Source(), Token)).TemplateFolder;
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(folder, "Assets/Other")));

        await Git(Work, "update-index", "--add", "--cacheinfo", $"120000,{await Blob("../../outside")},kits/walk/Assets/link");
        await Git(Work, "commit", "--quiet", "-m", "Link");
        await Push();
        Assert.Contains("symbolic link 'Assets/link'", (await Refused(Source())).Message);
    }

    [Fact]
    public async Task ATemplateOverTheLimitsIsRefused()
    {
        Assert.Contains("The limit is 3", (await Refused(Source(), new(Files: 3))).Message);
        Assert.Contains("The limit", (await Refused(Source(), new(Bytes: 1000))).Message);
        Assert.Empty(Directory.GetDirectories(At("sources")));
    }

    [Fact]
    public async Task ATemplateWithADamagedAssetLeavesNoProject()
    {
        foreach (var damaged in new[] { "[1]", "null", "{}", "{\"guid\":null}", "{\"guid\":7}" })
        {
            Write("kits/walk/Assets/Mannequin.gltf.meta", damaged);
            await Commit("Damaged");
            await Push();
            await Assert.ThrowsAsync<InvalidDataException>(() => Templates().Create(Remote, null, "kits/walk", At("game"), "Game", Token));
            Assert.DoesNotContain(_root.GetDirectories(), folder => folder.Name.StartsWith("game", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("Readme.txt", "README.txt")]
    [InlineData("Docs/a.txt", "docs/b.txt")]
    public async Task PathsThatDifferOnlyInCaseAreRefused(string one, string other)
    {
        var blob = await Blob("text");
        foreach (var path in new[] { one, other }) await Git(Work, "update-index", "--add", "--cacheinfo", $"100644,{blob},kits/walk/{path}");
        await Git(Work, "commit", "--quiet", "-m", "Case");
        await Push();
        var message = (await Refused(Source())).Message;
        Assert.Contains("the same file on Windows", message);
    }

    [Fact]
    public async Task ASubfolderCanBeUsedWhateverTheRestOfTheRepositoryHolds()
    {
        // The rest has a name that Git on Windows refuses to check out, and the attributes above the subfolder still count.
        Write(".gitattributes", "*.txt text eol=crlf\n");
        Write("kits/walk/Docs/lines.txt", "a\nb\n");
        await Commit("Attributes");
        var tree = await Git(Work, "ls-tree", "HEAD");
        var evil = await Tree([.. tree.Split('\n', StringSplitOptions.RemoveEmptyEntries), $"100644 blob {await Blob("x")}\tC:evil"]);
        var commit = (await Git(Work, "commit-tree", evil, "-m", "Evil")).Trim();
        await Git(Work, "push", "--quiet", Remote, commit + ":refs/heads/crafted");
        var folder = (await Templates().Sources.Fetch(Source("crafted"), Token)).TemplateFolder;
        Assert.Equal("a\r\nb\r\n", File.ReadAllText(Path.Combine(folder, "Docs", "lines.txt")));
    }

    [Fact]
    public void ARepositoryThatWasReadIsChosenOnlyWhenItIsNewAndNothingElseWasChosen()
    {
        Assert.Equal("new", TemplatePicker.Chosen("new", added: true, "empty", "empty"));
        Assert.Equal("walk", TemplatePicker.Chosen("new", added: true, "empty", "walk"));
        Assert.Equal("empty", TemplatePicker.Chosen("kit", added: false, "empty", "empty"));
    }

    [Theory]
    [InlineData("http://example.com/kit", "https")]
    [InlineData("git@github.com:owner/kit.git", "https")]
    [InlineData("ext::sh -c touch% evil", "https")]
    [InlineData("file:///kit", "https")]
    [InlineData("https://user:secret@example.com/kit", "credential helper")]
    [InlineData("https://example.com/kit?token=secret", "credential helper")]
    [InlineData("no-such-folder", "no folder")]
    public void AnAddressThatIsNotAPlainRepositoryIsRefused(string address, string reason)
    {
        var message = Assert.Throws<ArgumentException>(() => TemplateSource.At(address)).Message;
        Assert.Contains(reason, message);
        Assert.DoesNotContain("secret", message);
    }

    [Theory]
    [InlineData("--upload-pack=evil", null)]
    [InlineData("+main:main", null)]
    [InlineData(null, "../outside")]
    [InlineData(null, "kits/.git")]
    public void AReferenceOrSubfolderThatMeansSomethingElseToGitIsRefused(string? reference, string? folder) =>
        Assert.Throws<ArgumentException>(() => TemplateSource.At("https://example.com/kit", reference, folder));

    [Theory]
    [InlineData("fatal: could not read Username for 'https://example.com': terminal prompts disabled", "sign-in", false)]
    [InlineData("fatal: Authentication failed for 'https://example.com/kit/'", "sign-in", false)]
    [InlineData("fatal: repository 'https://example.com/kit/' not found", "no Git repository", false)]
    [InlineData("fatal: unable to access 'https://example.com/kit/': Could not resolve host: example.com", "Could not reach", true)]
    [InlineData("noise\nfatal: something new at https://token@example.com/kit", "something new at https://example.com", false)]
    public void GitErrorsBecomeInstructions(string error, string expected, bool offline)
    {
        var explained = TemplateSources.Explain(new("https://example.com/kit"), error);
        Assert.Contains(expected, explained.Message);
        Assert.Equal(offline, explained.Offline);
    }

    private TemplateSource Source(string? reference = null) => TemplateSource.At(Remote, reference, "kits/walk");

    private Task<TemplateSourceException> Refused(TemplateSource source, TemplateLimits? limits = null) =>
        Assert.ThrowsAsync<TemplateSourceException>(() => Templates(limits).Sources.Fetch(source, Token));

    private string At(string name) => Path.Combine(_root.FullName, name);

    private void Write(string file, string text)
    {
        var path = Path.Combine(Work, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private async Task Commit(string message)
    {
        await Git(Work, "add", "--all", "--force");
        await Git(Work, "commit", "--quiet", "-m", message);
    }

    private Task Push() => Git(Work, "push", "--quiet", Remote, "refs/heads/*:refs/heads/*", "refs/tags/*:refs/tags/*");

    private async Task<string> Blob(string text)
    {
        var file = At("blob");
        await File.WriteAllTextAsync(file, text, Token);
        return (await Git(Work, "hash-object", "-w", "--no-filters", file)).Trim();
    }

    /// <summary>Writes a tree object as it is, from entries in the format of <c>git mktree</c>.</summary>
    private async Task<string> Tree(params string[] entries)
    {
        using var data = new MemoryStream();
        foreach (var entry in entries.Select(entry => entry.Split('\t')).OrderBy(entry => entry[1], StringComparer.Ordinal))
        {
            var fields = entry[0].Split(' ');
            data.Write(System.Text.Encoding.UTF8.GetBytes($"{fields[0].TrimStart('0')} {entry[1]}\0"));
            data.Write(Convert.FromHexString(fields[2]));
        }
        var file = At("tree");
        await File.WriteAllBytesAsync(file, data.ToArray(), Token);
        return (await Git(Work, "hash-object", "-w", "--literally", "-t", "tree", file)).Trim();
    }

    private static async Task<string> Git(string repository, params string[] args) => (await GitRepository.Run(repository, args, Token)).Read();

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
