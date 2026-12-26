using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

public sealed partial class GitReader : ITagReader
{
    public Task<TagDetails?> TagAsync(Repository trustedRoot, string name, CancellationToken token) =>
        Task.Run<TagDetails?>(async () =>
        {
            var root = ValidateRoot(trustedRoot);
            var reference = "refs/tags/" + name;
            var fields = Encoding.UTF8.GetString(await RunAsync(root, token, "for-each-ref", "--count=1",
                "--format=%(refname)%00%(objectname)%00%(taggername)%00%(taggerdate:iso-strict)%00%(contents:subject)%00%(contents:signature)",
                reference)).Split('\0');
            // The name of a tag that is gone can be a folder of others now.
            if (fields.Length != 6 || fields[0] != reference) return null;
            // An annotated tag can be of another one. This follows them all.
            var target = Encoding.ASCII.GetString(await RunAsync(root, token, "rev-parse", "--verify", fields[1] + "^{}")).Trim();
            if (!IsId(fields[1]) || !IsId(target)) throw new InvalidDataException();
            var type = Encoding.ASCII.GetString(await RunAsync(root, token, "cat-file", "-t", target)).Trim();
            var annotated = fields[1] != target;
            return new TagDetails(name, fields[1], target)
            {
                TargetType = type,
                Commit = type == "commit" ? (await LogAsync(root, token, "--max-count=1", target)).Single() : null,
                // Without a tag object, the message and signature are those of the commit.
                Signed = annotated && fields[5].Trim().Length > 0,
                Tagger = annotated && fields[2].Length > 0 ? fields[2] : null,
                When = annotated ? ParseTime(fields[3]) : null,
                Subject = annotated && fields[4].Length > 0 ? fields[4] : null
            };
        }, token);
}
