using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly record struct GitSelection(string Path, bool Staged);
    private sealed record GitDetails(GitSelection Selection, string Diff, string[] History);

    private bool _sourceControlOpen;
    private GitRepository? _gitRepository;
    private GitStatus? _gitStatus;
    private string? _gitStatusError;
    private long _nextGitScan;
    private readonly Dictionary<GitSelection, GitChange> _gitChanges = [];
    private Task<(GitRepository? Repository, GitStatus? Status)>? _gitScan;
    private GitSelection? _gitSelection;
    private Task<GitDetails>? _gitDetailsJob;
    private GitDetails? _gitDetails;
    private bool _gitDetailsStale;
    private bool _gitShowHistory;
    private Task? _gitOperation;
    private CancellationTokenSource? _gitOperationCancel;
    private bool _gitChangesWorktree;
    private string _gitMessage = "";
    private GitChange? _gitDiscard;

    private void UpdateSourceControl()
    {
        if (_gitOperation is { IsCompleted: true } operation)
        {
            try
            {
                operation.GetAwaiter().GetResult();
                Report("Git command completed.");
            }
            catch (OperationCanceledException) { Report("Git command cancelled."); }
            catch (Exception error) { Report(error.GetBaseException().Message, error: true); }
            finally
            {
                _gitOperation = null;
                _gitOperationCancel!.Dispose();
                _gitOperationCancel = null;
                if (_gitChangesWorktree)
                {
                    _gitChangesWorktree = false;
                    _nextCheck = 0;
                    Try(RefreshLists);
                }
                _nextGitScan = 0;
            }
        }

        if (_gitScan is { IsCompleted: true } scan)
        {
            try
            {
                (_gitRepository, _gitStatus) = scan.GetAwaiter().GetResult();
                _gitStatusError = null;
                _gitChanges.Clear();
                foreach (var change in _gitStatus?.Changes ?? [])
                {
                    if (change.Staged) _gitChanges[new(change.Path, true)] = change;
                    if (change.Unstaged || change.Untracked) _gitChanges[new(change.Path, false)] = change;
                }
                if (_gitSelection is null && _gitRepository is { } scannedRepo && _gitChanges.Count > 0)
                {
                    var activeScene = new GitSelection(scannedRepo.RelativePath(_project.ScenePath(_sceneName)), false);
                    SelectGitChange(_gitChanges.ContainsKey(activeScene) ? activeScene : _gitChanges.Keys.First());
                }
                else if (_gitSelection is { } selected && !_gitChanges.ContainsKey(selected)
                    && _gitChanges.ContainsKey(selected with { Staged = !selected.Staged }))
                    SelectGitChange(selected with { Staged = !selected.Staged }, _gitShowHistory);
                _gitDetailsStale = true;
            }
            catch (Exception error)
            {
                var message = error.GetBaseException().Message;
                if (_gitStatusError != message) Log.Warning(message);
                _gitStatusError = message;
                _gitStatus = null;
                _gitRepository = null;
                _gitChanges.Clear();
            }
            _gitScan = null;
        }
        if (_gitOperation is null && _gitScan is null && Environment.TickCount64 >= _nextGitScan)
        {
            _nextGitScan = Environment.TickCount64 + 2000;
            var token = _shutdown.Token;
            _gitScan = Task.Run(async () =>
            {
                var repository = await GitRepository.Find(_project.PathOnDisk, token);
                return (repository, repository is null ? null : await repository.Status(token));
            }, token);
        }

        if (_gitDetailsJob is { IsCompleted: true } details)
        {
            var result = details.GetAwaiter().GetResult();
            if (result.Selection == _gitSelection) _gitDetails = result;
            _gitDetailsJob = null;
        }
        if (_sourceControlOpen && _gitDetailsStale && _gitDetailsJob is null && _gitOperation is null
            && _gitSelection is { } selection && _gitRepository is { } repo && _gitStatus is { } status)
        {
            _gitDetailsStale = false;
            var change = _gitChanges.GetValueOrDefault(selection);
            var token = _shutdown.Token;
            _gitDetailsJob = Task.Run(async () =>
            {
                string diff;
                string[] history;
                try
                {
                    var showDiff = change is not null && (selection.Staged ? change.Staged : change.Unstaged || change.Untracked);
                    diff = showDiff
                        ? await repo.Diff(change!, selection.Staged, status.Head is not null, token)
                        : "No changes in this view.";
                }
                catch (Exception error) { diff = error.GetBaseException().Message; }
                try { history = await repo.History(change?.OriginalPath ?? selection.Path, status.Head is not null, token); }
                catch (Exception error) { history = [error.GetBaseException().Message]; }
                const int limit = 100_000;
                if (diff.Length > limit) diff = diff[..limit] + "\n[Diff truncated]";
                return new GitDetails(selection, diff, history);
            });
        }
    }

    private string GitBadge(string absolutePath)
    {
        if (_gitRepository is not { } repo) return "";
        var path = repo.RelativePath(absolutePath);
        var staged = _gitChanges.GetValueOrDefault(new(path, true));
        var working = _gitChanges.GetValueOrDefault(new(path, false));
        if (staged is not null && working is { Untracked: true }) return $"[{staged.Index}?] ";
        return (working ?? staged) is { } change ? change.Icon + " " : "";
    }

    private void SelectGitFile(string absolutePath, bool showHistory = true)
    {
        if (_gitRepository is not { } repo) return;
        var path = repo.RelativePath(absolutePath);
        var working = _gitChanges.ContainsKey(new(path, false));
        var staged = _gitChanges.ContainsKey(new(path, true));
        SelectGitChange(new(path, staged && !working), showHistory || !working && !staged);
        _sourceControlOpen = true;
        if (showHistory) ImGui.SetWindowFocus(EditorDock.SourceControl);
    }

    private void SelectGitChange(GitSelection selection, bool showHistory = false)
    {
        _gitSelection = selection;
        _gitShowHistory = showHistory;
        _gitDetailsStale = true;
    }

    private void RunGit(string command, Func<CancellationToken, Action<string, bool>, Task> run, bool changesWorktree = false)
    {
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _gitOperationCancel = cancel;
        _gitChangesWorktree = changesWorktree;
        _consoleOpen = true;
        Report($"git {command}");
        _gitOperation = Task.Run(() => run(cancel.Token, (line, _) => Log.Info($"git: {line}")));
    }

    private void DrawSourceControl()
    {
        if (!_sourceControlOpen) return;
        ImGui.SetNextWindowSize(new(640 * Scale, 360 * Scale), ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(EditorDock.SourceControl, ref _sourceControlOpen)) DrawGitRepository();
        EditorWidgets.EndPanel();
    }

    private void DrawGitRepository()
    {
        if (_gitOperation is not null)
        {
            ImGui.TextColored(Muted, "Git command running");
            ImGui.SameLine();
            if (EditorWidgets.Action("Cancel") && _gitOperationCancel is { } cancel) _ = cancel.CancelAsync();
        }
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Refresh Git status")) _nextGitScan = 0;
        ImGui.SameLine();
        if (_gitStatusError is { } error)
        {
            EditorWidgets.WrappedText(error);
            return;
        }
        if (_gitRepository is not { } repo || _gitStatus is not { } status)
        {
            if (_gitScan is not null || _gitOperation is not null) EditorWidgets.EmptyState("Checking repository...");
            else
            {
                EditorWidgets.EmptyState("This project is not in a Git repository. Create one to commit, compare and restore scenes and assets.");
                if (EditorWidgets.Action("Init repository"))
                    RunGit("init", (token, log) => GitRepository.Init(_project.PathOnDisk, token, log));
            }
            return;
        }
        ImGui.TextUnformatted(status.Upstream is { } upstream
            ? $"{status.Branch}   +{status.Ahead} / -{status.Behind}   {upstream}"
            : $"{status.Branch}   (no upstream)");

        ImGui.BeginDisabled(_gitOperation is not null);
        var inline = ImGui.GetContentRegionAvail().X >= 340 * Scale;
        ImGui.SetNextItemWidth(inline ? ImGui.GetContentRegionAvail().X - 220 * Scale : -1);
        EditorWidgets.InputTextWithHint("##gitMessage", "Commit message", ref _gitMessage, 4096);
        if (inline) ImGui.SameLine();
        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(_gitMessage) || !status.Changes.Any(change => change.Staged)
            || status.Changes.Any(change => change.Conflict));
        if (EditorWidgets.Toolbar(EditorIcon.GitBranch, "Commit", EditorTone.Primary))
        {
            var message = _gitMessage;
            RunGit("commit", (token, log) => repo.Commit(message, token, log));
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!Editing || HasUnsavedScenes || _transformDrag is not null);
        if (EditorWidgets.Toolbar(EditorIcon.Download, "Pull")) RunGit("pull --ff-only", (token, log) => repo.Pull(token, log), changesWorktree: true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip("Fast-forward only. Save open scenes before pulling.");
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Upload, "Push", EditorTone.Positive)) RunGit("push", (token, log) => repo.Push(token, log));
        ImGui.EndDisabled();

        ImGui.Separator();
        var width = ImGui.GetContentRegionAvail().X;
        if (ImGui.BeginChild("##gitFiles", new Vector2(width * .36f, 0), ImGuiChildFlags.Borders))
        {
            DrawGitChanges("Staged", status.Changes.Where(file => file.Staged), staged: true);
            DrawGitChanges("Unstaged", status.Changes.Where(file => file.Unstaged), staged: false);
            DrawGitChanges("Untracked", status.Changes.Where(file => file.Untracked), staged: false);
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##gitDetails", Vector2.Zero, ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar))
            DrawGitDetails(repo, status);
        ImGui.EndChild();
    }

    private void DrawGitChanges(string label, IEnumerable<GitChange> changes, bool staged)
    {
        EditorWidgets.Section(EditorIcon.GitBranch, label);
        ImGui.PushID(label);
        foreach (var change in changes)
        {
            ImGui.PushID(change.Path);
            var selection = new GitSelection(change.Path, staged);
            var file = change.Path[(change.Path.LastIndexOf('/') + 1)..];
            EditorWidgets.ColoredText(change.Conflict ? Error : staged ? Accent : Warning, change.Icon);
            ImGui.SameLine();
            if (EditorWidgets.SelectionRow(DisplayName(file) + "###gitFile", selection == _gitSelection)) SelectGitChange(selection);
            if (ImGui.IsItemHovered())
                EditorWidgets.SetTooltip(change.OriginalPath is { } from ? $"{from} -> {change.Path}" : change.Path);
            ImGui.PopID();
        }
        ImGui.PopID();
    }

    private void DrawGitDetails(GitRepository repo, GitStatus status)
    {
        if (_gitSelection is not { } selection)
        {
            ImGui.TextColored(Muted, "Select a changed file or an asset to inspect it.");
            return;
        }
        ImGui.PushFont(EditorFonts.Semibold);
        EditorWidgets.WrappedText(selection.Path);
        ImGui.PopFont();
        if (EditorWidgets.Action("Diff")) _gitShowHistory = false;
        ImGui.SameLine();
        if (EditorWidgets.Action("History")) _gitShowHistory = true;
        if (_gitChanges.GetValueOrDefault(selection) is { } change)
        {
            ImGui.BeginDisabled(_gitOperation is not null);
            ImGui.SameLine();
            if (selection.Staged && change.Staged)
            {
                if (EditorWidgets.Action("Unstage")) RunGit("restore --staged", (token, log) => repo.Unstage(change, status.Head is not null, token, log));
            }
            else if (change.Unstaged || change.Untracked)
            {
                if (EditorWidgets.Action("Stage")) RunGit("add", (token, log) => repo.Stage(change, token, log));
                ImGui.SameLine();
                ImGui.BeginDisabled(change.Conflict || !Editing || HasUnsavedScenes || _transformDrag is not null);
                if (EditorWidgets.Action("Discard...", EditorTone.Danger))
                {
                    _gitDiscard = change;
                    ImGui.OpenPopup("Discard changes?");
                }
                ImGui.EndDisabled();
            }
            ImGui.EndDisabled();
        }
        DrawGitDiscard(repo);
        ImGui.Separator();
        if (_gitDetails is not { } details || details.Selection != selection) ImGui.TextColored(Muted, "Loading...");
        else if (!_gitShowHistory)
        {
            ImGui.PushFont(EditorFonts.Mono);
            ImGui.TextUnformatted(details.Diff);
            ImGui.PopFont();
        }
        else if (details.History.Length == 0) ImGui.TextColored(Muted, "No commits for this file.");
        else foreach (var entry in details.History) ImGui.TextUnformatted(entry);
    }

    private void DrawGitDiscard(GitRepository repo)
    {
        if (!EditorWidgets.BeginPopupModal("Discard changes?", ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (_gitDiscard is { } change)
        {
            EditorWidgets.WrappedText(change.Untracked ? $"Delete untracked file {change.Path}?"
                : $"Restore {change.Path} from the Git index?");
            ImGui.BeginDisabled(_gitOperation is not null || !Editing || HasUnsavedScenes || _transformDrag is not null
                || _gitChanges.GetValueOrDefault(new(change.Path, false)) != change);
            if (EditorWidgets.Dialog("Discard", EditorTone.Danger))
            {
                RunGit(change.Untracked ? "clean" : "restore --worktree",
                    (token, log) => repo.Discard(change, token, log), changesWorktree: true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        if (EditorWidgets.Dialog("Cancel")) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }
}
