using Vultured.Editor;

namespace Vultured.Tests;

public sealed class EditorGitTests
{
    [Fact]
    public void PorcelainV2PreservesPathsAndSeparatesIndexAndWorktree()
    {
        var status = GitStatus.Parse(string.Join('\0', "# branch.oid 0123456789", "# branch.head main",
            "# branch.upstream origin/main", "# branch.ab +3 -2",
            "1 MM N... 100644 100644 100644 a b Assets/a name.txt",
            "2 R. N... 100644 100644 100644 a b R100 Assets/renamed.txt", "Assets/original\nname.txt",
            "u UU N... 100644 100644 100644 100644 a b c Scenes/Main.scene.json",
            "? Assets/ untracked.txt", "! ignored", ""));

        Assert.Equal(("main", "origin/main", 3, 2), (status.Branch, status.Upstream, status.Ahead, status.Behind));
        Assert.Collection(status.Changes,
            file => Assert.Equal(("Assets/a name.txt", true, true), (file.Path, file.Staged, file.Unstaged)),
            file => Assert.Equal("Assets/original\nname.txt", file.OriginalPath),
            file => Assert.True(file.Conflict),
            file => Assert.Equal(("Assets/ untracked.txt", true), (file.Path, file.Untracked)));
    }

    [Fact]
    public async Task GitProjectCanStageUnstageCommitAndDiscard()
    {
        var directory = Directory.CreateTempSubdirectory("vultured-git-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = timeout.Token;
        try
        {
            var workspace = new Workspace(directory.CreateSubdirectory("project").FullName);
            var root = workspace.PathOnDisk;
            await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), "# existing\n", token);
            workspace.Initialize("Source control test");
            Assert.Equal("# existing\n", File.ReadAllText(Path.Combine(root, ".gitignore")));
            Assert.Contains("*.glb binary", File.ReadAllText(Path.Combine(root, ".gitattributes")));

            var parentRepo = await GitRepository.Find(root, token);
            Assert.Null(parentRepo);
            await GitRepository.Init(root, token);
            var repo = Assert.IsType<GitRepository>(await GitRepository.Find(workspace.Assets, token));
            await Configure(root);

            const string asset = "Assets/notes [v1].txt";
            var assetFile = Path.Combine(root, asset);
            const string initialText = "Initial asset\n";
            await File.WriteAllTextAsync(assetFile, initialText, token);
            var initial = await repo.Status(token);
            Assert.Null(initial.Head);
            var untracked = Assert.Single(initial.Changes, change => change.Path == asset);
            Assert.True(untracked.Untracked);
            Assert.Contains("+Initial asset", await repo.Diff(untracked, staged: false, hasHead: false, token));

            await repo.Stage(untracked, token);
            var added = Assert.Single((await repo.Status(token)).Changes, change => change.Path == asset);
            Assert.True(added.Staged);
            await repo.Unstage(added, hasHead: false, token);
            Assert.True(Assert.Single((await repo.Status(token)).Changes, change => change.Path == asset).Untracked);
            await repo.Stage(untracked, token);
            await repo.Commit("Add notes", token);
            Assert.Contains("Add notes", Assert.Single(await repo.History(asset, hasHead: true, token)));
            var branch = (await repo.Status(token)).Branch;
            var remote = directory.CreateSubdirectory("remote.git").FullName;
            await Git(remote, "init", "--bare");
            await Git(root, "remote", "add", "origin", remote);
            await Git(root, "push", "--set-upstream", "origin", branch);
            var peerRoot = Path.Combine(directory.FullName, "peer");
            await Git(directory.FullName, "clone", "--branch", branch, remote, peerRoot);
            await Configure(peerRoot);

            await File.WriteAllTextAsync(assetFile, "Staged asset\n", token);
            await repo.Stage(Assert.Single((await repo.Status(token)).Changes, change => change.Path == asset), token);
            await File.WriteAllTextAsync(assetFile, "Working asset\n", token);
            var mixed = Assert.Single((await repo.Status(token)).Changes, change => change.Path == asset);
            Assert.True(mixed.Staged && mixed.Unstaged);
            Assert.Contains("+Staged asset", await repo.Diff(mixed, staged: true, hasHead: true, token));
            Assert.Contains("+Working asset", await repo.Diff(mixed, staged: false, hasHead: true, token));
            await repo.Discard(mixed, token);
            Assert.Equal("Staged asset", File.ReadAllText(assetFile).TrimEnd());
            await repo.Unstage(Assert.Single((await repo.Status(token)).Changes, change => change.Path == asset), hasHead: true, token);
            await repo.Discard(Assert.Single((await repo.Status(token)).Changes, change => change.Path == asset), token);
            Assert.Equal("Initial asset", File.ReadAllText(assetFile).TrimEnd());
            Assert.DoesNotContain((await repo.Status(token)).Changes, change => change.Path == asset);

            var scenePath = workspace.ScenePath("Main");
            var sceneChange = Assert.Single((await repo.Status(token)).Changes, change => change.Path == "Scenes/Main.scene.json");
            await repo.Stage(sceneChange, token);
            await repo.Commit("Add scene", token);
            Assert.Equal(1, (await repo.Status(token)).Ahead);
            await repo.Push(token);
            Assert.Equal(0, (await repo.Status(token)).Ahead);

            var peer = Assert.IsType<GitRepository>(await GitRepository.Find(peerRoot, token));
            await peer.Pull(token);
            Assert.True(File.Exists(Path.Combine(peerRoot, "Scenes/Main.scene.json")));
            await File.WriteAllTextAsync(Path.Combine(peerRoot, asset), "Peer edit\n", token);
            await peer.Stage(Assert.Single((await peer.Status(token)).Changes), token);
            await peer.Commit("Edit notes", token);
            await peer.Push(token);
            await Git(root, "fetch", "origin");
            Assert.Equal(1, (await repo.Status(token)).Behind);
            await repo.Pull(token);
            Assert.Equal("Peer edit", File.ReadAllText(assetFile).TrimEnd());

            var scene = workspace.Load("Main").Scene;
            scene.Root.Children[0].Name = "Renamed scene node";
            Workspace.Write(scenePath, SceneSerializer.Save(scene));
            sceneChange = Assert.Single((await repo.Status(token)).Changes, change => change.Path == "Scenes/Main.scene.json");
            var sceneDiff = await repo.Diff(sceneChange, staged: false, hasHead: true, token);
            Assert.Contains("Renamed scene node", sceneDiff);
            Assert.Contains("name:", sceneDiff);
        }
        finally
        {
            // Git marks loose objects read-only on Windows.
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
                if (file.IsReadOnly) file.IsReadOnly = false;
            directory.Delete(recursive: true);
        }

        async Task Configure(string repository)
        {
            await Git(repository, "config", "--local", "user.name", "Vultured Tests");
            await Git(repository, "config", "--local", "user.email", "vultured-tests@example.invalid");
            await Git(repository, "config", "--local", "commit.gpgsign", "false");
            await Git(repository, "config", "--local", "core.hooksPath", Path.Combine(directory.FullName, "disabled-hooks"));
        }

        async Task Git(string repository, params string[] args) =>
            (await GitRepository.Run(repository, args, token)).Read();
    }
}
