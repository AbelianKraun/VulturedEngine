namespace Vultured.Editor;

internal sealed record GitChange(string Path, char Index, char Worktree, string? OriginalPath = null, bool Conflict = false)
{
    public bool Untracked => Index == '?';
    public bool Staged => !Untracked && !Conflict && Index != '.';
    public bool Unstaged => !Untracked && (Conflict || Worktree != '.');
    public string Icon => Conflict ? "[!]" : Untracked ? "[?]" : $"[{Index}{Worktree}]";
}

internal sealed record GitStatus(string Branch, string? Head, string? Upstream, int Ahead, int Behind, GitChange[] Changes)
{
    public static GitStatus Parse(string porcelain)
    {
        var branch = "";
        string? head = null, upstream = null;
        int ahead = 0, behind = 0;
        var changes = new List<GitChange>();
        var records = porcelain.Split('\0');
        for (var index = 0; index < records.Length; index++)
        {
            var record = records[index];
            if (record.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = record[14..];
            else if (record.StartsWith("# branch.oid ", StringComparison.Ordinal) && record[13..] != "(initial)")
                head = record[13..];
            else if (record.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = record[18..];
            else if (record.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var counts = record[12..].Split(' ');
                ahead = int.Parse(counts[0], System.Globalization.CultureInfo.InvariantCulture);
                behind = -int.Parse(counts[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (record.StartsWith("? ", StringComparison.Ordinal)) changes.Add(new(record[2..], '?', '?'));
            else if (record.Length > 0 && record[0] is '1' or '2' or 'u')
            {
                var count = record[0] switch { '1' => 9, '2' => 10, _ => 11 };
                var fields = record.Split(' ', count);
                var original = record[0] == '2' ? records[++index] : null;
                changes.Add(new(fields[^1], fields[1][0], fields[1][1], original, record[0] == 'u'));
            }
        }
        return new(branch == "(detached)" && head is not null ? $"Detached at {head[..Math.Min(8, head.Length)]}" : branch,
            head, upstream, ahead, behind, changes.ToArray());
    }
}
