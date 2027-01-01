namespace RepoLark.Tests;

// Writes the settings of a test repository at once, as starting `git config` for each is slow on Windows and macOS.
internal static class TestConfig
{
    public static void Add(string repository, params (string Name, string Value)[] settings)
    {
        var config = Path.Combine(repository, ".git", "config");
        var lines = File.ReadAllLines(config).ToList();
        foreach (var (name, value) in settings)
        {
            // The middle of a name with three parts, such as branch.main.remote, can have dots and capitals of its own.
            var (first, last) = (name.IndexOf('.'), name.LastIndexOf('.'));
            var section = first == last ? $"[{name[..first]}]" : $"[{name[..first]} \"{Escape(name[(first + 1)..last])}\"]";
            Remove(lines, section, name[(last + 1)..]);
            lines.Add(section);
            lines.Add($"\t{name[(last + 1)..]} = \"{Escape(value).Replace("\n", "\\n")}\"");
        }
        File.WriteAllText(config, string.Join('\n', lines) + "\n");
    }

    // Git writes some settings itself, and which ones depends on the system. Left there, the name would have two values.
    private static void Remove(List<string> lines, string section, string key)
    {
        var inside = false;
        lines.RemoveAll(line =>
        {
            if (line.StartsWith('[')) inside = line.Equals(section, StringComparison.OrdinalIgnoreCase);
            return inside && line.Split('=')[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
