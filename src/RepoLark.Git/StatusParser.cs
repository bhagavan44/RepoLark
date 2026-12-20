using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public static class StatusParser
{
    public static RepositoryStatus Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        string? head = null, oid = null, upstream = null, counts = null;
        var files = new List<FileChange>();
        while (!data.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var line = Next(ref data);
            if (line.StartsWith("# branch.head ")) head = line[14..];
            else if (line.StartsWith("# branch.oid ")) oid = line[13..];
            else if (line.StartsWith("# branch.upstream ")) upstream = line[18..];
            else if (line.StartsWith("# branch.ab ")) counts = line[12..];
            else if (line.StartsWith("# ") || line.StartsWith("! ")) continue;
            else if (line.StartsWith("? ")) files.Add(new(line[2..], "??"));
            else
            {
                var fields = line.FirstOrDefault() switch
                {
                    '1' => 9,
                    '2' => 10,
                    'u' => 11,
                    _ => throw new InvalidDataException()
                };
                var parts = line.Split(' ', fields);
                if (parts.Length != fields || parts[1].Length != 2 || parts[^1].Length == 0)
                    throw new InvalidDataException();

                var original = line[0] == '2' ? Next(ref data) : null;
                files.Add(new(parts[^1], parts[1], original));
            }
        }

        if (string.IsNullOrEmpty(head) || string.IsNullOrEmpty(oid))
            throw new InvalidDataException();

        var branch = head == "(detached)" ? $"Detached at {oid[..Math.Min(8, oid.Length)]}" :
            oid == "(initial)" ? $"{head} · No commits" : head;
        var tracking = upstream is null ? "No upstream" : $"{upstream}  {counts ?? "Unknown"}";
        return new(branch, tracking, files, oid == "(initial)" ? null : oid);
    }

    private static string Next(ref ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        if (end <= 0) throw new InvalidDataException();
        var value = Encoding.UTF8.GetString(data[..end]);
        data = data[(end + 1)..];
        return value;
    }
}
