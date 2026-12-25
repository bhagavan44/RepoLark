using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Cloning one submodule, or moving it to the commit that the repository around it records. The steps are Git's own, one by
// one: "git submodule update" would clone a second time after a failure, and can be set to merge or to run a command.
public sealed partial class GitRemoteSync : ISubmoduleUpdater
{
    public Task<UpdatedSubmodule> UpdateSubmoduleAsync(Repository trustedRoot, SubmodulePlan reviewed, SubmoduleAccess access,
        bool interactive, IProgress<string>? progress, CancellationToken token) => InRepositoryAsync(trustedRoot, token, async root =>
    {
        var path = reviewed.Submodule.Path;
        var reader = new GitReader(Executable);
        var steps = (await reader.PlanSubmodulesAsync(trustedRoot, [path], access, token))[0];
        if (steps.Plan.Key != reviewed.Key)
            throw new RefusedException($"{path} is not as it was when you reviewed it, so nothing was done. Review it again.");
        if (steps.Plan.Blocked is { } reason) throw new RefusedException($"{path} was left as it is. {reason}");
        var before = await AroundAsync(root);
        var done = steps.Folder is { } folder
            ? await InRepositoryAsync(folder, token, place => MoveAsync(reader, folder, place, steps, access, interactive, progress, token))
            : await CloneSubmoduleAsync(reader, root, steps, access, interactive, progress, token);
        return await AroundAsync(root) == before ? done
            : Also(done, "The index or commit of the repository around it changed meanwhile, which RepoLark did not do.");
    });

    private static UpdatedSubmodule Also(UpdatedSubmodule done, string problem, string? detail = null) =>
        done with { Problem = done.Problem == null ? problem : $"{done.Problem} {problem}", Detail = done.Detail ?? detail };

    private static bool IsGitFailure(Exception ex) => ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidDataException;

    // The index as it is on disk, and the commit. Neither is changed by an update.
    private async Task<string> AroundAsync(string root)
    {
        var none = CancellationToken.None;
        var index = Path.GetFullPath((await LinesAsync(root, none, 0, "rev-parse", "--git-path", "index"))[0], root);
        var head = await LinesAsync(root, none, 1, "rev-parse", "--quiet", "--verify", "HEAD");
        return $"{string.Concat(head)} {(File.Exists(index) ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(index, none))) : "")}";
    }

    private Task<bool> HasAsync(string folder, string commit, CancellationToken token) => Task.Run(async () =>
        (await StartAsync(folder, Prepare(folder, ["cat-file", "-e", commit + "^{commit}"]), null, token)).Exit == 0, token);

    private Task CheckOutAsync(string place, string commit) =>
        // No token: stopping it part way would leave the files half changed.
        RunAsync(place, CancellationToken.None, "-c", "submodule.recurse=false", "-c", "advice.detachedHead=false",
            "checkout", "--quiet", "--detach", "--no-overwrite-ignore", commit, "--");

    // Asks for one commit by itself, which no branch or tag of the remote may lead to.
    private Task FetchCommitAsync(string folder, string remote, string commit, string[] pins, bool interactive, IProgress<string>? progress,
        CancellationToken token) =>
        NetworkAsync(folder, interactive, progress, token, push: false,
            [.. pins, "fetch", "--progress", "--no-tags", "--recurse-submodules=no", "--no-prune", "--", remote, commit]);

    private static string[] Pins(bool local) => ["-c", "protocol.ext.allow=never", "-c", $"protocol.file.allow={(local ? "always" : "never")}",
        "-c", "submodule.recurse=false", "-c", "fetch.recurseSubmodules=false"];

    private async Task<UpdatedSubmodule> MoveAsync(GitReader reader, Repository folder, string place, GitReader.SubmoduleSteps steps,
        SubmoduleAccess access, bool interactive, IProgress<string>? progress, CancellationToken token)
    {
        var (path, commit) = (steps.Plan.Submodule.Path, steps.Plan.Submodule.Recorded!);
        var kept = default(RecoveryRef);
        var plan = steps.Plan;
        if (plan.Contacts != null)
        {
            var remote = (await RemoteConfig.ReadAsync(Config(place, token))).First(remote => remote.IsDefault).Name;
            try
            {
                await FetchFromAsync(place, remote, prune: false, interactive, progress, token);
                if (!await HasAsync(place, commit, token))
                    await FetchCommitAsync(place, remote, commit, Pins(steps.Local), interactive, progress, token);
            }
            catch (Exception ex) when (IsGitFailure(ex) && ex is not RepositoryRefusedException)
            {
                throw new SubmoduleException($"{path} could not be fetched. It is still at {Short8(plan.Submodule.Place.Commit)}, with its files as they were. {Next(ex)}", ex);
            }
            if (!await HasAsync(place, commit, token)) throw NotThere(path, commit, $"It is still at {Short8(plan.Submodule.Place.Commit)}.");
        }
        // A fetch can take long, and what comes next writes files.
        if (await reader.StandingAsync(folder, plan.Submodule, access, token) is { } reason)
            throw new RefusedException($"{path} was left at {Short8(plan.Submodule.Place.Commit)}. {reason}");
        token.ThrowIfCancellationRequested();
        if (plan.Stranded is { } stranded) kept = await new GitWriter(Executable).KeepAsync(folder, stranded.Tip.Id, RecoveryKind.Submodule, token);
        Exception? failure = null;
        try
        {
            await CheckOutAsync(place, commit);
        }
        catch (Exception ex) when (IsGitFailure(ex))
        {
            failure = ex;
        }
        var after = access.Look(path);
        var done = new UpdatedSubmodule(path, commit) { Kept = kept };
        if (after.Commit == commit) return failure == null ? done : Also(done, HookProblem, Detail(failure));
        throw new SubmoduleException($"{path} is at {Short8(after.Commit)}, not at {Short8(commit)}. Git could not check out the files. Open it and look at Changes.",
            failure ?? new GitException("Git command failed.", ""));
    }

    private const string HookProblem = "It is at the commit, but Git or a hook in it reported a problem.";

    private static string? Detail(Exception ex) => (ex as GitException)?.Detail ?? ex.Message;

    private static string Short8(string? commit) => commit == null ? "no commit" : commit[..Math.Min(8, commit.Length)];

    private static SubmoduleException NotThere(string path, string commit, string state) => new(
        $"{path} was not updated. Its remote does not have the recorded commit {Short8(commit)}. {state} Whoever recorded that commit may still have to push it.",
        new GitException("Git command failed.", ""));

    private static string Next(Exception ex) => ex switch
    {
        SyncException { Kind: SyncFailure.SignIn } => "Sign in to its server through Git, then try it again.",
        SyncException { Kind: SyncFailure.Offline } => "Check the connection and its address, then try it again.",
        GitException => "Check its address, and whether you may read it there, then try it again.",
        _ => "Check access to the folder, then try it again."
    };

    // Clones beside the place where Git keeps submodules, and takes the result there only once the recorded commit is in it.
    // So what fails or is stopped before that leaves nothing in the working tree, and nothing that Git would find.
    private async Task<UpdatedSubmodule> CloneSubmoduleAsync(GitReader reader, string root, GitReader.SubmoduleSteps steps, SubmoduleAccess access,
        bool interactive, IProgress<string>? progress, CancellationToken token)
    {
        var (path, commit, name) = (steps.Plan.Submodule.Path, steps.Plan.Submodule.Recorded!, steps.Name!);
        // As Git sees both, with links followed, so that one can point to the other.
        var top = Path.GetFullPath((await LinesAsync(root, token, 0, "rev-parse", "--show-toplevel"))[0]);
        var git = await reader.GitFolderAsync(root, token);
        var pending = Path.Combine(git, $"repolark-submodule-{Guid.NewGuid():N}");
        var (made, tree) = (Path.Combine(pending, "git"), Path.Combine(pending, "tree"));
        var stored = Path.Combine([git, "modules", .. name.Split('/')]);
        var place = Path.Combine([top, .. path.Split('/')]);
        try
        {
            Directory.CreateDirectory(pending);
            var pins = Pins(steps.Local);
            try
            {
                await NetworkAsync(root, interactive, progress, token, push: false, [.. pins, "clone", "--progress", "--no-checkout",
                    "--no-recurse-submodules", "--no-local", "--origin", "origin", $"--separate-git-dir={made}", "--", steps.Written!, tree]);
                if (!await HasAsync(tree, commit, token)) await FetchCommitAsync(tree, "origin", commit, pins, interactive, progress, token);
            }
            catch (Exception ex) when (IsGitFailure(ex))
            {
                if (ex is GitException && File.Exists(Path.Combine(made, "HEAD")) && !await HasAsync(tree, commit, token))
                    throw new SubmoduleException(NotThere(path, commit, "Nothing was left behind.").Message, ex);
                throw new SubmoduleException($"{path} could not be cloned. Nothing was left behind. {Next(ex)}", ex);
            }
            if (!await HasAsync(tree, commit, token)) throw NotThere(path, commit, "Nothing was left behind.");
            await RunAsync(tree, token, "config", "core.worktree", Slashes(Path.GetRelativePath(stored, place)));

            // Someone can have put something there during the clone.
            if (access.Look(path) is { Kind: not (SubmodulePlaceKind.Missing or SubmodulePlaceKind.Empty) } other)
                throw new RefusedException($"{path} was not updated. {other.Problem ?? "Something else is in its folder now."} Nothing was left behind.");
            if (await reader.StoredAsync(root, name, token) is { } taken) throw new RefusedException($"{path} was not updated. {taken}");
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
            Directory.CreateDirectory(place);
            Directory.Move(made, stored);
            try
            {
                await File.WriteAllTextAsync(Path.Combine(place, ".git"), $"gitdir: {Slashes(Path.GetRelativePath(place, stored))}\n", CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Delete(stored); // It was cloned just now, so nothing in it is the user's.
                throw;
            }
        }
        catch (Exception ex) when (IsGitFailure(ex) && ex is not (SubmoduleException or RefusedException or RepositoryRefusedException))
        {
            throw new SubmoduleException($"{path} was cloned, but could not be put in place. It was taken away again. {Next(ex)}", ex);
        }
        finally
        {
            Delete(pending);
        }

        // It is there now, as after "git submodule init". From here nothing stops it.
        var none = CancellationToken.None;
        var done = new UpdatedSubmodule(path, commit);
        Exception? failure = null;
        try
        {
            if (steps.Plan.Configured == null) await RunAsync(root, none, "config", "--local", $"submodule.{name}.url", steps.Written!);
            await RunAsync(root, none, "config", "--local", $"submodule.{name}.active", "true");
        }
        catch (Exception ex) when (IsGitFailure(ex))
        {
            done = Also(done, "Its address could not be written to .git/config. Run git submodule init for it in a terminal.", Detail(ex));
        }
        try
        {
            await CheckOutAsync(place, commit);
        }
        catch (Exception ex) when (IsGitFailure(ex))
        {
            failure = ex;
        }
        if (access.Look(path) is { Branch: null, Commit: { } at } && at == commit) return failure == null ? done : Also(done, HookProblem, Detail(failure));
        throw new SubmoduleException($"{path} was cloned, but Git could not check out its files. Run git submodule update for it in a terminal to try that again.",
            failure ?? new GitException("Git command failed.", ""));
    }

    private static string Slashes(string path) => OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
}
