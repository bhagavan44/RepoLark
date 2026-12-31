using System.Text;

namespace RepoLark.Tests;

// Writes the settings of a test repository at once, as starting `git config` for each is slow on Windows and macOS.
internal static class TestConfig
{
    public static void Add(string repository, params (string Name, string Value)[] settings)
    {
        var text = new StringBuilder();
        foreach (var (name, value) in settings)
        {
            // The middle of a name with three parts, such as branch.main.remote, can have dots and capitals of its own.
            var (first, last) = (name.IndexOf('.'), name.LastIndexOf('.'));
            var section = first == last ? name[..first] : $"{name[..first]} \"{Escape(name[(first + 1)..last])}\"";
            text.Append($"[{section}]\n\t{name[(last + 1)..]} = \"{Escape(value).Replace("\n", "\\n")}\"\n");
        }
        var config = Path.Combine(repository, ".git", "config");
        Assert.True(File.Exists(config), config);
        File.AppendAllText(config, text.ToString());
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
