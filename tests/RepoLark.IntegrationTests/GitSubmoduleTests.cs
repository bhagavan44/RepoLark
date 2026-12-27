using System.Diagnostics;
using System.Security.Cryptography;
using RepoLark.Core;
using RepoLark.Git;
using RepoLark.Infrastructure;
using RepoLark.Tests;

namespace RepoLark.IntegrationTests;

// Reading submodules, and cloning or moving them one by one, with a real Git and bare repositories beside it.
public sealed class GitSubmoduleTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RepoLark-submodules-");
    private static readonly string Git = GitReader.Discover() ?? throw new InvalidOperationException("Git is needed.");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    // Submodules, by their path, that the user trusts.
    private readonly HashSet<string> _trusted = [];
    private string _program = Git;

    private string Main => At("orchard");
    private Repository Repository => new(Main);
    private GitReader Reader => new(_program);
    private GitRemoteSync Sync => new(_program);
    private SubmoduleAccess Access => new(path => SubmoduleFolder.Look(Main, path), path =>
    {
        if (!_trusted.Contains(path)) return Task.FromResult<Repository?>(null);
        var (folder, target) = (Inside(path), RepositoryInspector.Locate(Inside(path)));
        return Task.FromResult<Repository?>(new(folder)
        {
            Verify = () => RepositoryInspector.Require(folder, target), VerifyGitTarget = actual => RepositoryInspector.CheckGitTarget(target, actual)
        });
    });

    // As the app writes paths, also for names with "/" in them. Git writes "/" on every system.
    private string At(string name) => Path.GetFullPath(Path.Combine(_root.FullName, name));
    private string Inside(string path) => Path.GetFullPath(Path.Combine(Main, path));

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        if (OperatingSystem.IsWindows())
            foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private static string Run(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(Git) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToArray()) start.Environment.Remove(key);
        foreach (var argument in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
            "-c", "protocol.file.allow=always", "-c", "push.negotiate=false", .. arguments]) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(Token);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, errors.Result);
        return output.TrimEnd('\r', '\n');
    }

    private string Grow(string folder, string file, string text)
    {
        File.WriteAllText(Path.Combine(folder, file), text);
        Run(folder, "add", "--all");
        Run(folder, "commit", "--quiet", "-m", $"Change {file}");
        return Run(folder, "rev-parse", "HEAD");
    }

    // A bare remote with two commits, and the clone that made it.
    private string[] Seeds(string name, string format = "sha1")
    {
        Run(_root.FullName, "init", "--quiet", "--bare", "--initial-branch=main", "--object-format=" + format, name + ".git");
        Run(_root.FullName, "init", "--quiet", "--initial-branch=main", "--object-format=" + format, name + "-source");
        var source = At(name + "-source");
        string[] commits = [Grow(source, "seed.txt", "one\n"), Grow(source, "seed.txt", "two\n")];
        Run(source, "remote", "add", "origin", At(name + ".git"));
        Run(source, "push", "--quiet", "origin", "main");
        return commits;
    }

    // The repository records the second commit of each, and none is there yet.
    private string[] Prepare(string format = "sha1", params string[] names)
    {
        if (names.Length == 0) names = ["seeds"];
        Run(_root.FullName, "init", "--quiet", "--initial-branch=main", "--object-format=" + format, "start");
        Grow(At("start"), "readme.txt", "apples\n");
        string[] commits = [];
        foreach (var name in names)
        {
            commits = Seeds(name, format);
            Run(At("start"), "submodule", "--quiet", "add", At(name + ".git"), "libs/" + name);
        }
        Run(At("start"), "commit", "--quiet", "-m", "Add submodules");
        Run(_root.FullName, "clone", "--quiet", At("start"), Main);
        Run(Main, "config", "protocol.file.allow", "always");
        return commits;
    }

    private void There(string path = "libs/seeds")
    {
        Run(Main, "submodule", "--quiet", "update", "--init", "--", path);
        _trusted.Add(path);
    }

    private void Record(string commit, string path = "libs/seeds") => Run(Main, "update-index", "--add", "--cacheinfo", $"160000,{commit},{path}");

    private async Task<Submodule> ReadAsync(string path = "libs/seeds") =>
        (await Reader.SubmodulesAsync(Repository, Access, Token)).Single(submodule => submodule.Path == path);

    private async Task<SubmodulePlan> PlanAsync(string path = "libs/seeds") =>
        Assert.Single(await Reader.PreviewSubmodulesAsync(Repository, [path], Access, Token));

    private Task<UpdatedSubmodule> UpdateAsync(SubmodulePlan plan, IProgress<string>? progress = null, CancellationToken? token = null) =>
        Sync.UpdateSubmoduleAsync(Repository, plan, Access, interactive: false, progress, token ?? Token);

    private string Around() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Inside(".git/index")))) + Run(Main, "rev-parse", "HEAD")
        + Run(Main, "for-each-ref") + File.ReadAllText(Inside(".gitmodules"));

    // Everything in a submodule that a refusal must leave as it was.
    private string Everything(string path = "libs/seeds") => string.Join('\n', Run(Inside(path), "for-each-ref"), Run(Inside(path), "rev-parse", "HEAD"),
        Run(Inside(path), "ls-files", "--stage"), string.Join('\n', Directory.GetFiles(Inside(path)).Order().Select(file => file + File.ReadAllText(file))));

    private void NothingLeft(string path = "libs/seeds")
    {
        Assert.Empty(Directory.GetFileSystemEntries(Inside(path)));
        Assert.False(Path.Exists(Inside(".git/modules/" + path)));
        Assert.Empty(Directory.GetDirectories(Inside(".git"), "repolark-*"));
        Assert.DoesNotContain($"submodule.{path}.", Run(Main, "config", "--list", "--local"));
    }

    // Git, noting each command and where it runs. The commands it starts itself are noted too.
    private string Watched(string more = "")
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a shell script in place of Git.");
        var calls = At("calls");
        File.WriteAllText(calls, "");
        ShellScript.Write(_program = At("watched-git"), $"echo \"$PWD: $*\" >> '{calls}'\n{more}\nexec '{Git}' \"$@\"");
        return calls;
    }

    private static readonly string[] Network = [" clone ", " fetch ", " ls-remote --heads", " submodule ", " pull "];

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public async Task AFreshOneIsClonedToTheRecordedCommitAndTheIndexStaysTheSame(string format)
    {
        var commits = Prepare(format);
        Run(Inside(""), "config", "submodule.recurse", "true");
        var read = await ReadAsync();
        Assert.Equal((commits[1], commits[1], SubmodulePlaceKind.Empty, true, null), (read.Recorded, read.Committed, read.Place.Kind, read.IsListed, read.Refused));
        var before = Around();
        var plan = await PlanAsync();
        Assert.Equal((null, true, false), (plan.Blocked, plan.IsNew, plan.Differs));
        Assert.Equal(At("seeds.git"), Path.GetFullPath(plan.Contacts!.Display));
        var steps = new List<string>();
        var done = await UpdateAsync(plan, new Lines(steps));
        Assert.Equal((commits[1], null), (done.Commit, done.Problem));
        Assert.Equal(before, Around());
        Assert.NotEmpty(steps);

        // Git finds it as if it had done this itself.
        Assert.Equal("two\n", File.ReadAllText(Inside("libs/seeds/seed.txt")).ReplaceLineEndings("\n"));
        Assert.Equal("gitdir: ../../.git/modules/libs/seeds\n", File.ReadAllText(Inside("libs/seeds/.git")));
        Assert.Equal("../../../../libs/seeds", Run(Inside("libs/seeds"), "config", "core.worktree"));
        Assert.StartsWith(" " + commits[1], Run(Main, "submodule", "status"));
        Assert.Equal(("", ""), (Run(Main, "status", "--porcelain"), Run(Inside("libs/seeds"), "status", "--porcelain")));
        Assert.Equal((At("seeds.git"), "true"), (Path.GetFullPath(Run(Main, "config", "submodule.libs/seeds.url")), Run(Main, "config", "submodule.libs/seeds.active")));
        Assert.Empty(Directory.GetDirectories(Inside(".git"), "repolark-*"));
        Assert.True((await ReadAsync()).IsAtRecorded);
        Assert.Contains("already", (await PlanAsync()).Blocked);
        Run(Main, "submodule", "--quiet", "update");
    }

    private sealed class Lines(List<string> lines) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (lines) lines.Add(value);
        }
    }

    [Fact]
    public async Task EveryStateIsToldAndGitRunsOnlyInTrustedOnes()
    {
        var commits = Prepare("sha1", "seeds", "tools", "docs");
        foreach (var path in new[] { "libs/seeds", "libs/tools" }) Run(Main, "submodule", "--quiet", "update", "--init", "--", path);
        // Settings in a submodule that run programs. Reading files alone does not.
        var ran = At("ran");
        foreach (var path in new[] { "libs/seeds", "libs/tools" })
        {
            ShellScript.Write(Inside($".git/modules/{path}/fsmonitor"), $"echo x >> '{ran}'\n");
            Run(Inside(path), "config", "core.fsmonitor", Inside($".git/modules/{path}/fsmonitor"));
        }
        File.Delete(ran);
        File.WriteAllText(Inside("libs/seeds/seed.txt"), "mine\n");
        File.WriteAllText(Inside("libs/seeds/new.txt"), "new\n");
        Run(Inside("libs/tools"), "checkout", "--quiet", "HEAD~1");
        File.Delete(ran);
        _trusted.Add("libs/tools");

        var calls = Watched();
        var all = await Reader.SubmodulesAsync(Repository, Access, Token);
        Assert.Equal(["libs/docs", "libs/seeds", "libs/tools"], all.Select(submodule => submodule.Path));
        Assert.Equal(SubmodulePlaceKind.Empty, all[0].Place.Kind);
        // Only its files were read, which say the commit but not the changes.
        Assert.False(all[1].IsTrusted);
        Assert.Null(all[1].Work);
        Assert.True(all[1].IsAtRecorded);
        Assert.Equal((0, 1), (all[2].Work!.Ahead, all[2].Work!.Behind));
        Assert.False(File.Exists(ran));
        var lines = File.ReadAllLines(calls);
        Assert.DoesNotContain(lines, line => line.StartsWith(Inside("libs/seeds"), StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => Network.Any((line + " ").Contains));

        _trusted.Add("libs/seeds");
        var seeds = await ReadAsync();
        Assert.Equal((1, 1, 0), (seeds.Work!.Changed, seeds.Work.Untracked, seeds.Work.Conflicted));
        Assert.False(File.Exists(ran));

        // Another commit is staged, one is not in .gitmodules, one has no address, one has no folder.
        Record(commits[0]);
        Run(Main, "config", "--file", ".gitmodules", "--remove-section", "submodule.libs/docs");
        Run(Main, "config", "--file", ".gitmodules", "--unset", "submodule.libs/tools.url");
        Directory.Delete(Inside("libs/docs"));
        all = await Reader.SubmodulesAsync(Repository, Access, Token);
        Assert.Equal((false, SubmodulePlaceKind.Missing), (all[0].IsListed, all[0].Place.Kind));
        Assert.Equal((commits[0], false), (all[1].Recorded, all[1].Committed == commits[0]));
        Assert.Null(all[2].Source);
        Assert.Contains("no entry in .gitmodules", (await PlanAsync("libs/docs")).Blocked);
    }

    [Fact]
    public async Task NothingIsContactedBeforeItIsApproved()
    {
        Prepare("sha1", "seeds", "tools");
        There("libs/tools");
        var later = Grow(At("tools-source"), "seed.txt", "three\n");
        Run(At("tools-source"), "push", "--quiet", "origin", "main");
        Record(later, "libs/tools");
        var calls = Watched();
        var plans = await Reader.PreviewSubmodulesAsync(Repository, ["libs/seeds", "libs/tools"], Access, Token);
        Assert.All(plans, plan => Assert.Null(plan.Blocked));
        Assert.All(plans, plan => Assert.NotNull(plan.Contacts));
        Assert.DoesNotContain(File.ReadAllLines(calls), line => Network.Any((line + " ").Contains));
        // Then only the one that was approved.
        await UpdateAsync(plans[1]);
        var contacted = File.ReadAllLines(calls).Where(line => Network.Any((line + " ").Contains)).ToArray();
        Assert.StartsWith(Inside("libs/tools") + ":", MacPaths.Short(Assert.Single(contacted)));
        Assert.Contains("--recurse-submodules=no", contacted[0]);
        Assert.Equal(later, Run(Inside("libs/tools"), "rev-parse", "HEAD"));
        Assert.Empty(Directory.GetFileSystemEntries(Inside("libs/seeds")));
    }

    [Fact]
    public async Task ChangesInItAreNeverWrittenOver()
    {
        var commits = Prepare();
        There();
        Record(commits[0]);
        var clean = await PlanAsync();
        Assert.Equal((null, null), (clean.Blocked, clean.Contacts));

        async Task RefusedAsync(string reason)
        {
            var before = Everything();
            Assert.Contains(reason, (await PlanAsync()).Blocked);
            // As if it had come up after the review.
            var failure = await Assert.ThrowsAsync<RefusedException>(() => UpdateAsync(clean));
            Assert.StartsWith("libs/seeds is not as it was", failure.Message);
            Assert.Equal(before, Everything());
        }
        var child = Inside("libs/seeds");
        File.WriteAllText(Path.Combine(child, "seed.txt"), "mine\n");
        await RefusedAsync("1 changed file");
        Run(child, "update-index", "--assume-unchanged", "seed.txt");
        await RefusedAsync("told not to look at seed.txt");
        Run(child, "update-index", "--no-assume-unchanged", "seed.txt");
        Run(child, "checkout", "--quiet", "--", "seed.txt");
        Run(child, "bisect", "start");
        await RefusedAsync("bisect");
        Run(child, "bisect", "reset");
        // One that Git ignores, where the recorded commit has a file.
        var third = Grow(At("seeds-source"), "tool.log", "theirs\n");
        Run(At("seeds-source"), "push", "--quiet", "origin", "main");
        Run(child, "fetch", "--quiet");
        File.WriteAllText(Inside(".git/modules/libs/seeds/info/exclude"), "*.log\n");
        File.WriteAllText(Path.Combine(child, "tool.log"), "mine\n");
        Record(third);
        await RefusedAsync("tool.log");
        // One that is in nobody's way stays.
        File.Move(Path.Combine(child, "tool.log"), Path.Combine(child, "note.txt"));
        await UpdateAsync(await PlanAsync());
        Assert.Equal(("mine\n", "theirs\n"), (File.ReadAllText(Path.Combine(child, "note.txt")),
            File.ReadAllText(Path.Combine(child, "tool.log")).ReplaceLineEndings("\n")));
    }

    [Fact]
    public async Task WhatComesUpDuringTheFetchStopsTheCheckout()
    {
        Prepare();
        There();
        Record(Grow(At("seeds-source"), "tool.txt", "theirs\n"));
        Run(At("seeds-source"), "push", "--quiet", "origin", "main");
        Watched($"case \"$*\" in *'fetch --progress'*) echo mine > '{Inside("libs/seeds/tool.txt")}';; esac");
        var head = Run(Inside("libs/seeds"), "rev-parse", "HEAD");
        var failure = await Assert.ThrowsAsync<RefusedException>(async () => await UpdateAsync(await PlanAsync()));
        Assert.Contains("libs/seeds was left at", failure.Message);
        Assert.Contains("tool.txt", failure.Message);
        Assert.Equal(("mine\n", head), (File.ReadAllText(Inside("libs/seeds/tool.txt")), Run(Inside("libs/seeds"), "rev-parse", "HEAD")));
    }

    [Fact]
    public async Task CommitsThatNothingElseLeadsToAreKeptAndABranchStays()
    {
        var commits = Prepare();
        There();
        var child = Inside("libs/seeds");
        var loose = Grow(child, "mine.txt", "mine\n");
        var read = await ReadAsync();
        Assert.Equal((1, 0), (read.Work!.Ahead, read.Work.Behind));
        var plan = await PlanAsync();
        Assert.Equal((1, loose), (plan.Stranded!.Count, plan.Stranded.Tip.Id));
        var around = Around();
        var done = await UpdateAsync(plan);
        Assert.Equal((loose, RecoveryKind.Submodule), (done.Kept!.Commit, done.Kept.Kind));
        Assert.Equal(loose, Run(child, "rev-parse", done.Kept.Name));
        Assert.Contains(await Reader.KeptAsync(new(child), Token), kept => kept.Ref == done.Kept);
        Assert.Equal(around, Around());

        Run(child, "switch", "--quiet", "-c", "work");
        var own = Grow(child, "more.txt", "more\n");
        plan = await PlanAsync();
        Assert.Equal((null, "work"), (plan.Stranded, plan.Submodule.Place.Branch));
        Assert.Null((await UpdateAsync(plan)).Kept);
        Assert.Equal((own, commits[1]), (Run(child, "rev-parse", "work"), Run(child, "rev-parse", "HEAD")));
    }

    [Fact]
    public async Task AnAddressThatChangedIsShownAndTheOneInUseStays()
    {
        Prepare();
        Seeds("moved");
        // As a user on Windows can write it, with "\" there.
        Run(Main, "remote", "set-url", "origin", At("start"));
        Run(Main, "submodule", "--quiet", "init");
        Run(Main, "config", "--file", ".gitmodules", "submodule.libs/seeds.url", "../moved.git");
        var config = Run(Main, "config", "--list", "--local");
        var plan = await PlanAsync();
        Assert.True(plan.Differs);
        Assert.Equal((At("moved.git"), At("seeds.git"), At("seeds.git")), (Path.GetFullPath(plan.Listed!.Display),
            Path.GetFullPath(plan.Configured!.Display), Path.GetFullPath(plan.Contacts!.Display)));
        // It changes once more after the review.
        Run(Main, "config", "submodule.libs/seeds.url", At("moved.git"));
        await Assert.ThrowsAsync<RefusedException>(() => UpdateAsync(plan));
        Run(Main, "config", "submodule.libs/seeds.url", At("seeds.git"));
        await UpdateAsync(await PlanAsync());
        Assert.Equal(At("seeds.git"), Path.GetFullPath(Run(Inside("libs/seeds"), "config", "remote.origin.url")));
        Assert.Equal(config, Run(Main, "config", "--list", "--local"));
        _trusted.Add("libs/seeds");
        Run(Inside("libs/seeds"), "remote", "set-url", "origin", "https://user:secret@example.invalid/seeds.git");
        Record(new string('a', 40));
        plan = await PlanAsync();
        Assert.Equal((true, "example.invalid/seeds"), (plan.Differs, plan.Remote!.Display));
        Assert.Contains("password", plan.Blocked);
        Assert.DoesNotContain("secret", plan.ToString());
    }

    [Theory]
    [InlineData("update", "!touch ran", "command of its own")]
    [InlineData("name", "../../hooks", "would lead out")]
    [InlineData("url", "--upload-pack=touch ran", "hyphen")]
    [InlineData("url", "ext::sh -c touch% ran", "helper program")]
    [InlineData("url", "https://user:secret@example.invalid/x", "password")]
    [InlineData("url", "../../../../../../../../../../../../../x", "leads away")]
    public async Task AHostileEntryIsRefusedAndRunsNothing(string key, string value, string reason)
    {
        Prepare();
        if (key == "name") Run(Main, "config", "--file", ".gitmodules", "--rename-section", "submodule.libs/seeds", "submodule." + value);
        else Run(Main, "config", "--file", ".gitmodules", "submodule.libs/seeds." + key, value);
        var before = File.ReadAllText(Inside(".git/config"));
        var plan = await PlanAsync();
        Assert.Contains(reason, plan.Blocked);
        Assert.DoesNotContain("secret", plan.ToString());
        var failure = await Assert.ThrowsAsync<RefusedException>(() => UpdateAsync(plan));
        Assert.Contains("libs/seeds", failure.Message);
        Assert.Empty(Directory.GetFileSystemEntries(Inside("libs/seeds")));
        Assert.Empty(_root.EnumerateFiles("ran", SearchOption.AllDirectories));
        Assert.False(Path.Exists(Inside(".git/modules")));
        Assert.Equal(before, File.ReadAllText(Inside(".git/config")));
    }

    [Fact]
    public async Task HostilePathsAreRefused()
    {
        var commit = Prepare()[1];
        // Only .gitmodules names these. Git takes neither into an index.
        foreach (var (name, path) in new[] { ("up", "../out"), ("dash", "-lib"), ("git", ".git/hooks") })
        {
            Run(Main, "config", "--file", ".gitmodules", $"submodule.{name}.path", path);
            Run(Main, "config", "--file", ".gitmodules", $"submodule.{name}.url", At("seeds.git"));
            Assert.NotNull((await ReadAsync(path)).Refused);
            Assert.NotNull((await PlanAsync(path)).Blocked);
        }
        // Capital letters: a link in the commit could take the place of the folder.
        Record(commit, "LIBS/tools");
        Assert.Contains("capital letters", (await ReadAsync("LIBS/tools")).Refused);
        Assert.Contains("capital letters", (await PlanAsync()).Blocked);
        Run(Main, "update-index", "--force-remove", "LIBS/tools");

        if (OperatingSystem.IsWindows()) return;
        var plan = await PlanAsync();
        Assert.Null(plan.Blocked);
        Directory.Delete(Inside("libs"), recursive: true);
        Directory.CreateDirectory(At("outside"));
        Directory.CreateSymbolicLink(Inside("libs"), At("outside"));
        await Assert.ThrowsAsync<RefusedException>(() => UpdateAsync(plan));
        Assert.Contains("link", (await PlanAsync()).Blocked);
        Assert.Empty(Directory.GetFileSystemEntries(At("outside")));
    }

    [Fact]
    public async Task ALinkThatAppearsDuringTheCloneIsNotFollowed()
    {
        Prepare();
        Directory.CreateDirectory(At("outside"));
        Watched($"case \"$*\" in *' clone '*) rmdir '{Inside("libs/seeds")}' '{Inside("libs")}'; ln -s '{At("outside")}' '{Inside("libs")}';; esac");
        var failure = await Assert.ThrowsAsync<RefusedException>(async () => await UpdateAsync(await PlanAsync()));
        Assert.Contains("link", failure.Message);
        Assert.Empty(Directory.GetFileSystemEntries(At("outside")));
        Assert.False(Path.Exists(Inside(".git/modules")));
    }

    [Fact]
    public async Task AFolderOnThisComputerNeedsGitsOwnSetting()
    {
        Prepare();
        Run(Main, "config", "--unset", "protocol.file.allow");
        Assert.Contains("protocol.file.allow", (await PlanAsync()).Blocked);
    }

    [Fact]
    public async Task OneThatCannotBeReachedSaysSoAndTheOthersGoOn()
    {
        Prepare("sha1", "gone", "seeds");
        Directory.Move(At("gone.git"), At("away.git"));
        var before = Around();
        var plans = await Reader.PreviewSubmodulesAsync(Repository, ["libs/gone", "libs/seeds"], Access, Token);
        var calls = Watched();
        var failure = await Assert.ThrowsAsync<SubmoduleException>(() => UpdateAsync(plans[0]));
        Assert.StartsWith("libs/gone could not be cloned. Nothing was left behind. Check its address", failure.Message);
        Assert.NotEmpty(failure.Detail);
        // Git itself would have tried it twice.
        Assert.Single(File.ReadAllLines(calls), line => line.Contains(" clone "));
        NothingLeft("libs/gone");
        await UpdateAsync(plans[1]);
        Assert.Equal(before, Around());

        // Tried again when the user asks for it.
        Directory.Move(At("away.git"), At("gone.git"));
        await UpdateAsync(await PlanAsync("libs/gone"));
        Assert.True((await ReadAsync("libs/gone")).IsAtRecorded);
    }

    [Fact]
    public async Task ACommitThatTheRemoteLacksIsNamed()
    {
        Prepare("sha1", "seeds", "tools");
        There("libs/tools");
        var missing = new string('a', 40);
        Record(missing);
        Record(missing, "libs/tools");
        var failure = await Assert.ThrowsAsync<SubmoduleException>(async () => await UpdateAsync(await PlanAsync()));
        Assert.Contains("libs/seeds was not updated. Its remote does not have the recorded commit aaaaaaaa", failure.Message);
        NothingLeft();
        var head = Run(Inside("libs/tools"), "rev-parse", "HEAD");
        failure = await Assert.ThrowsAsync<SubmoduleException>(async () => await UpdateAsync(await PlanAsync("libs/tools")));
        Assert.Contains("libs/tools", failure.Message);
        Assert.Contains($"still at {head[..8]}", failure.Message);
        Assert.Equal(head, Run(Inside("libs/tools"), "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task ACommitThatOnlyItsIdLeadsToIsFetched()
    {
        Prepare();
        There();
        Run(At("seeds.git"), "config", "uploadpack.allowAnySHA1InWant", "true");
        var loose = Grow(At("seeds-source"), "loose.txt", "loose\n");
        Run(At("seeds-source"), "push", "--quiet", "origin", "HEAD:refs/review/1");
        Record(loose);
        await UpdateAsync(await PlanAsync());
        Assert.Equal(loose, Run(Inside("libs/seeds"), "rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppingInTheMiddleLeavesItAsItWas(bool there)
    {
        Prepare();
        if (there)
        {
            There();
            Record(Grow(At("seeds-source"), "seed.txt", "three\n"));
            Run(At("seeds-source"), "push", "--quiet", "origin", "main");
        }
        var before = Around() + (there ? Everything() : "");
        var reached = At("reached");
        // The clone is whole by then, which is the latest that it can be stopped.
        Watched($"case \"$*\" in *' clone '*|*'fetch --progress'*) '{Git}' \"$@\" || exit; touch '{reached}'; sleep 60;; esac");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = UpdateAsync(await PlanAsync(), token: stop.Token);
        while (!File.Exists(reached) && !running.IsCompleted) await Task.Delay(20, Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        if (there) Run(Inside("libs/seeds"), "update-ref", "refs/remotes/origin/main", "HEAD"); // A fetch may move this.
        else NothingLeft();
        Assert.Equal(before, Around() + (there ? Everything() : ""));
        _program = Git;
        await UpdateAsync(await PlanAsync());
        Assert.True((await ReadAsync()).IsAtRecorded);
    }

    [Fact]
    public async Task WhatIsInsideASubmoduleIsLeftToTheUser()
    {
        Prepare("sha1", "seeds");
        Seeds("inner");
        var source = At("seeds-source");
        Run(source, "submodule", "--quiet", "add", At("inner.git"), "inner");
        Run(source, "commit", "--quiet", "-m", "Nest");
        Run(source, "push", "--quiet", "origin", "main");
        Record(Run(source, "rev-parse", "HEAD"));
        await UpdateAsync(await PlanAsync());
        Assert.Empty(Directory.GetFileSystemEntries(Inside("libs/seeds/inner")));
        Assert.Equal("libs/seeds", Assert.Single(await Reader.SubmodulesAsync(Repository, Access, Token)).Path);
        _trusted.Add("libs/seeds");
        // One level further, by opening it.
        var child = Inside("libs/seeds");
        var nested = Assert.Single(await Reader.SubmodulesAsync(new(child), new(path => SubmoduleFolder.Look(child, path), _ => Task.FromResult<Repository?>(null)), Token));
        Assert.Equal(("inner", SubmodulePlaceKind.Empty), (nested.Path, nested.Place.Kind));

        // Git does not run in it when only the one around it is trusted.
        Run(child, "submodule", "--quiet", "update", "--init");
        var calls = Watched();
        File.WriteAllText(Path.Combine(child, "inner", "seed.txt"), "mine\n");
        ShellScript.Write(At("filter"), $"touch '{At("ran")}'; cat");
        Run(Path.Combine(child, "inner"), "config", "filter.x.clean", At("filter"));
        File.WriteAllText(Path.Combine(Run(Path.Combine(child, "inner"), "rev-parse", "--absolute-git-dir"), "info", "attributes"), "* filter=x\n");
        Assert.Equal((0, 0), (await ReadAsync()).Work is { } work ? (work.Changed, work.Untracked) : (-1, -1));
        Assert.False(File.Exists(At("ran")));
        Assert.DoesNotContain(File.ReadAllLines(calls), line => line.Contains("/inner:"));
    }

    [Fact]
    public async Task AHookThatFailsAfterTheCheckoutIsToldAndAnotherWaySetIsNotTaken()
    {
        var commits = Prepare();
        There();
        Run(Main, "config", "submodule.libs/seeds.update", "merge");
        ShellScript.Write(Inside(".git/modules/libs/seeds/hooks/post-checkout"), "echo 'the hook said no' >&2\nexit 1\n");
        Record(commits[0]);
        var plan = await PlanAsync();
        Assert.Equal("merge", plan.OtherWay);
        var done = await UpdateAsync(plan);
        Assert.Contains("hook", done.Problem);
        Assert.Contains("the hook said no", done.Detail);
        Assert.Equal(commits[0], Run(Inside("libs/seeds"), "rev-parse", "HEAD"));
        // The user's own command is refused as well.
        Run(Main, "config", "submodule.libs/seeds.update", "!touch ran");
        Assert.Contains("command of its own", (await PlanAsync()).Blocked);
    }

    [Fact]
    public async Task AnEarlierCopyIsNotTakenOver()
    {
        Prepare();
        There();
        Run(Main, "submodule", "--quiet", "deinit", "--force", "libs/seeds");
        Assert.Contains("earlier copy", (await PlanAsync()).Blocked);
    }

    [Fact]
    public async Task ALinkedWorktreeHasItsOwn()
    {
        var commits = Prepare();
        Run(Main, "worktree", "add", "--quiet", At("linked"));
        var tree = new Repository(At("linked"));
        var access = new SubmoduleAccess(path => SubmoduleFolder.Look(tree.RootPath, path), _ => Task.FromResult<Repository?>(null));
        var plan = Assert.Single(await Reader.PreviewSubmodulesAsync(tree, ["libs/seeds"], access, Token));
        Assert.Equal(commits[1], (await Sync.UpdateSubmoduleAsync(tree, plan, access, false, null, Token)).Commit);
        Assert.StartsWith(" " + commits[1], Run(tree.RootPath, "submodule", "status"));
        Assert.Empty(Directory.GetFileSystemEntries(Inside("libs/seeds")));
    }
}
