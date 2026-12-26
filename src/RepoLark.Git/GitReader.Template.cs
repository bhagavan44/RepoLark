using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : IPullRequestTemplateReader
{
    private const int LongestTemplate = 64 * 1024;

    // Where hosts look for one, in their order. From the commit and not from disk, where a link could lead anywhere.
    public Task<string?> PullRequestTemplateAsync(Repository trustedRoot, string commit, CancellationToken token) =>
        Task.Run(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            if (!IsId(commit)) throw new InvalidDataException();
            foreach (var folder in new[] { ".github/", ".azuredevops/", "", "docs/" })
            {
                string[] command = ["--literal-pathspecs", "ls-tree", "-z", "--full-tree", commit];
                var listed = Encoding.UTF8.GetString(await RunAsync(root, token, folder.Length == 0 ? command : [.. command, "--", folder]));
                foreach (var entry in listed.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (entry.Split('\t', 2) is not [var about, var path] || about.Split(' ') is not [var mode, "blob", var id] || !IsId(id)) continue;
                    if (!mode.StartsWith("100", StringComparison.Ordinal)
                        || path[folder.Length..].ToLowerInvariant() is not ("pull_request_template.md" or "pull_request_template.txt" or "pull_request_template")) continue;
                    var found = (await BlobsAsync(root, [id], token))[id];
                    if (found.Content is not { Length: <= LongestTemplate } content) return null;
                    return Encoding.UTF8.GetString(content).TrimStart('\uFEFF').Replace("\r\n", "\n");
                }
            }
            return null;
        }, token);
}
