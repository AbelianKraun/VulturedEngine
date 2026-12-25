using Vultured.Logic;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] ProblemOperations() =>
    [
        Async("problems_list", "List the project's problems: C# errors and warnings, missing assets and scripts, scenes that do not load, broken shaders and surface graphs, "
            + "failed imports, and what the last Play or player session left (exceptions, reports from App.Problems, shader and validation errors).", true, async (a, token) =>
        {
            var file = new ProblemFile(project);
            var problems = new ProblemList();
            var refresh = a.Flag("refresh") ?? true;
            problems.Load(file.Read());
            if (refresh)
            {
                problems.Replace(ProblemOrigin.Import, ProjectScan.Import(Assets));
                var (types, logic) = await CompileProblems(problems, token);
                ShaderCache.Directory ??= ProjectAssets.ShaderDirectory(project.PathOnDisk);
                problems.ReplaceScan(ProjectScan.Run(project, types, logic));
            }
            var source = Choice<ProblemSource>(a, "source");
            var items = problems.Items().Where(problem => source is null || problem.Source == source).ToArray();
            var counts = ProblemList.Count(items);
            return new { counts.Errors, counts.Warnings, counts.Blocking, problems = items };
        }, [Flag("refresh", "Compile and check the saved project now (the default). False returns only what the editor or player last saw.", false),
            Value("source", $"One group: {string.Join(", ", Enum.GetNames<ProblemSource>())}.", false)]),
        Sync("problems_clear", "Forget the problems the editor or player saw, in a running editor too. A problem whose cause is still in the project comes back with the next check.", false, a =>
        {
            var file = new ProblemFile(project);
            var source = Choice<ProblemSource>(a, "source");
            var before = file.Read();
            var kept = before.Where(problem => source is not null && problem.Source != source).ToArray();
            if (kept.Length < before.Length) file.Write(kept);
            return new { cleared = before.Length - kept.Length };
        }, [Value("source", $"One group: {string.Join(", ", Enum.GetNames<ProblemSource>())}. Omit for all.", false)]),
        Sync("code_editor", "Read which code editor opens scripts for this user, the ones installed, and the command that opens a file.", true, a =>
        {
            var settings = CodeEditorSettings.Read(CodeEditorSettings.UserPath);
            var installed = new[] { CodeEditorKind.VisualStudio, CodeEditorKind.VisualStudioCode, CodeEditorKind.Rider }
                .Select(kind => new { editor = kind, path = CodeEditors.Find(kind) }).Where(item => item.path is not null).ToArray();
            string[]? command = null;
            if (a.TextOrNull("file") is { } file)
            {
                var start = ProjectIde.Command(project, Path.ChangeExtension(project.ProjectFile, ".slnx"), settings,
                    Path.GetFullPath(file, project.PathOnDisk), a.Index("line") ?? 0, a.Index("column") ?? 0);
                command = [start.FileName, .. start.ArgumentList];
            }
            return new { settings.Editor, settings.Command, installed, open = command };
        }, [Value("file", "A file relative to the project, to see the command that opens it.", false),
            new Parameter("line", "integer", "Line in the file, from 1.", false), new Parameter("column", "integer", "Column, from 1.", false)]),
        Sync("code_editor_configure", "Choose the code editor that opens scripts, for this user and every project.", false, a =>
        {
            var current = CodeEditorSettings.Read(CodeEditorSettings.UserPath);
            var settings = new CodeEditorSettings(Choice(a, "editor", current.Editor), a.TextOrNull("command") ?? current.Command);
            settings.Save(CodeEditorSettings.UserPath);
            return settings;
        }, [Value("editor", "Automatic, VisualStudioCode, VisualStudio, Rider or Custom.", false),
            Value("command", "For Custom: a program and its arguments with {file}, {line}, {column} and {project}, for example \"C:/Tools/editor.exe\" {file}:{line}.", false)]),
    ];

    /// <summary>Compiles the scripts into <paramref name="problems"/> and returns the behaviours and what graphs can use, or null when they do not compile.</summary>
    private async Task<(string[]? Behaviours, LogicType[]? Logic)> CompileProblems(ProblemList problems, CancellationToken token)
    {
        try
        {
            var artifact = await Scripts.Compile(token);
            problems.Replace(ProblemOrigin.Compile, artifact.Problems);
            problems.ForgetEdited(project);
            var assembly = new ScriptAssembly(artifact.Assembly);
            try { return (assembly.Types, [.. LogicType.BuiltIn, .. assembly.DescribeLogic()]); }
            finally { assembly.Unload(); }
        }
        catch (ScriptCompileException error)
        {
            problems.Replace(ProblemOrigin.Compile, error.Problems);
            return (null, null);
        }
    }

    private static T? Choice<T>(System.Text.Json.JsonElement args, string name) where T : struct, Enum =>
        args.TextOrNull(name) is null ? null : Choice(args, name, default(T));
}
