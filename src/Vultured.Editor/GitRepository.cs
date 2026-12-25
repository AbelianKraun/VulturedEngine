using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Vultured.Editor;

internal sealed class GitRepository(string root)
{
    public string Root { get; } = root;
    internal sealed record Result(int ExitCode, string Output, string Error)
    {
        public string Read()
        {
            if (ExitCode != 0) throw new InvalidOperationException(Error.Trim() is { Length: > 0 } error
                ? error : $"Git exited with code {ExitCode}.");
            return Output;
        }
    }

    public static async Task<GitRepository?> Find(string directory, CancellationToken token)
    {
        var result = await Run(directory, ["rev-parse", "--show-toplevel"], token);
        if (result.ExitCode == 128 && result.Error.StartsWith("fatal: not a git repository", StringComparison.Ordinal))
            return null;
        return new(result.Read().TrimEnd('\r', '\n'));
    }

    public static async Task Init(string directory, CancellationToken token, Action<string, bool>? log = null) =>
        (await Run(directory, ["init"], token, log)).Read();

    public async Task<GitStatus> Status(CancellationToken token) =>
        GitStatus.Parse((await Run(Root, ["--no-optional-locks", "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all"], token)).Read());

    public string RelativePath(string absolutePath) => Path.GetRelativePath(Root, absolutePath).Replace(Path.DirectorySeparatorChar, '/');

    public Task Stage(GitChange change, CancellationToken token, Action<string, bool>? log = null) =>
        Execute(change is { Worktree: 'R', OriginalPath: { } original }
            ? ["add", "--", change.Path, original] : ["add", "--", change.Path], token, log);

    public Task Unstage(GitChange change, bool hasHead, CancellationToken token, Action<string, bool>? log = null)
    {
        string[] paths = change is { Index: 'R', OriginalPath: { } original } ? [change.Path, original] : [change.Path];
        return Execute(hasHead ? ["restore", "--staged", "--", .. paths] : ["rm", "--cached", "-f", "--", .. paths], token, log);
    }

    public async Task Discard(GitChange change, CancellationToken token, Action<string, bool>? log = null)
    {
        if (change.Conflict || (!change.Unstaged && !change.Untracked))
            throw new InvalidOperationException("Discard requires an unstaged or untracked file.");
        var current = await Status(token);
        if (!current.Changes.Contains(change) || change.Untracked && Directory.Exists(Path.Combine(Root, change.Path)))
            throw new InvalidOperationException("The selected file changed since the last Git status. Refresh and retry.");
        await Execute(change.Untracked ? ["clean", "-f", "--", change.Path]
            : ["restore", "--worktree", "--", change.Path], token, log);
    }

    public Task Commit(string message, CancellationToken token, Action<string, bool>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return Execute(["commit", "-m", message], token, log);
    }

    public Task Pull(CancellationToken token, Action<string, bool>? log = null) =>
        Execute(["pull", "--ff-only"], token, log);

    public Task Push(CancellationToken token, Action<string, bool>? log = null) =>
        Execute(["push"], token, log);

    public async Task<string[]> History(string path, bool hasHead, CancellationToken token)
    {
        if (!hasHead) return [];
        return (await Run(Root, ["log", "-20", "--follow", "--format=%h  %as  %s", "--", path], token))
            .Read().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<string> Diff(GitChange change, bool staged, bool hasHead, CancellationToken token)
    {
        var path = change.Path;
        var original = staged ? change.OriginalPath ?? path : path;
        if (!change.Conflict && path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var before = staged
                    ? change.Index != 'A' && hasHead ? (await Run(Root, ["show", "HEAD:" + original], token)).Read() : null
                    : change.Untracked ? null : (await Run(Root, ["show", ":" + original], token)).Read();
                var after = staged
                    ? change.Index == 'D' ? null : (await Run(Root, ["show", ":" + path], token)).Read()
                    : change.Worktree == 'D' ? null : await File.ReadAllTextAsync(Path.Combine(Root, path), token);
                return SceneMerge.Diff(before, after);
            }
            catch (Exception error) when (error is JsonException or IOException or InvalidOperationException or ArgumentException)
            {
                // Legacy scenes and invalid JSON can still be inspected with Git's text diff.
            }
        }
        if (change.Untracked)
        {
            var diff = await Run(Root, ["diff", "--no-index", "--no-ext-diff", "--no-textconv", "--no-color", "--", "/dev/null", path], token);
            return diff.ExitCode == 1 && (diff.Error.Length == 0 || diff.Output.StartsWith("diff --git ", StringComparison.Ordinal))
                ? diff.Output : diff.Read();
        }
        string[] paths = original == path ? [path] : [original, path];
        string[] options = staged ? ["--cached"] : [];
        return (await Run(Root, ["diff", "--no-ext-diff", "--no-textconv", "--no-color", .. options,
            "--", .. paths], token)).Read();
    }

    private async Task Execute(string[] args, CancellationToken token, Action<string, bool>? log) =>
        (await Run(Root, args, token, log)).Read();

    internal static async Task<Result> Run(string directory, string[] args, CancellationToken token, Action<string, bool>? log = null,
        string executable = "git")
    {
        token.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new(executable)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            },
        };
        process.StartInfo.Environment["LC_ALL"] = "C";
        process.StartInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var argument in new[] { "--no-pager", "--literal-pathspecs" }.Concat(args))
            process.StartInfo.ArgumentList.Add(argument);
        try { process.Start(); }
        catch (Win32Exception error) when (error.NativeErrorCode == 2)
        {
            throw new InvalidOperationException("Git was not found on PATH.", error);
        }
        using var cancel = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var output = Read(process.StandardOutput, false);
        var errors = Read(process.StandardError, true);
        await Task.WhenAll(process.WaitForExitAsync(), output, errors);
        token.ThrowIfCancellationRequested();
        return new(process.ExitCode, await output, await errors);

        async Task<string> Read(StreamReader reader, bool stderr)
        {
            if (log is null) return await reader.ReadToEndAsync();
            var text = new StringBuilder();
            while (await reader.ReadLineAsync() is { } line)
            {
                log(line, stderr);
                text.AppendLine(line);
            }
            return text.ToString();
        }
    }
}
