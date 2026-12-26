using System.Globalization;
using System.Text.RegularExpressions;

namespace RepoLark.Core;

public enum OperationKind
{
    Stage, Unstage, Commit, UndoCommit, SaveCopy, Discard, RestoreDiscarded,
    RemoveRecovery, CreateStash, ApplyStash, PopStash, UndoStash,
    SwitchBranch, CreateBranch, RemoveBranch, DeleteBranches, RestoreBranches,
    RenameBranch, DeleteBranch, CreateTag, DeleteTag, RestoreTag, Merge, UndoMerge,
    Amend, UndoAmend, Reset, UndoReset, EditCommits, UndoEditCommits, CherryPick, UndoCherryPick, Revert, Resolve, Finish, Abort,
    Fetch, Pull, Push, Publish, ReplaceCommits, MergeStage, Clone, CreateRepository,
    AddRemote, RenameRemote, ChangeRemote, RemoveRemote,
    AddWorktree, RemoveWorktree, ClearWorktrees,
    UpdateSubmodule,
    CreatePullRequest
}

// Uncertain is a write that was stopped after it began, so nobody can say whether it took effect.
public enum OperationState { Queued, Running, Succeeded, Failed, Canceled, Uncertain }

// Why an operation failed, as far as it changes what the user can do about it.
public enum OperationCause
{
    None, SignIn, Offline, Refused, Conflicts, Unfinished,
    // The repository was not as it was when the user asked, so RepoLark did nothing.
    Changed,
    // A bulk pull left this repository alone.
    Skipped,
    Access, Git, Other
}

public enum OperationStep { Counting, Compressing, Receiving, Resolving, Writing, Updating }

// How far Git is: a known step and two numbers. Nothing else that Git or a remote writes gets this far.
public sealed partial record OperationProgress(OperationStep Step, int Done, int Total)
{
    public static OperationProgress? Parse(string line)
    {
        if (Counted().Match(line) is not { Success: true } found
            || !int.TryParse(found.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var done)
            || !int.TryParse(found.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var total)) return null;
        return new(Enum.Parse<OperationStep>(found.Groups[1].Value), done, total);
    }

    [GeneratedRegex(@"^(?:remote: )?(Counting|Compressing|Receiving|Resolving|Writing|Updating) (?:objects|deltas|files):\s+\d+% \(([0-9]+)/([0-9]+)\)")]
    private static partial Regex Counted();
}

// What is known about one operation at one moment. It has no field for Git's output, a path, an address or a
// message, so none of those can reach a history or a log. Name is the repository's name as the app shows it.
// Repository tells repositories apart while the app runs, and says nothing about where they are.
public sealed record OperationEvent(long Id, OperationKind Kind, string Name, int Repository, OperationState State,
    DateTimeOffset Started, TimeSpan Elapsed)
{
    public OperationCause Cause { get; init; }
    public int? ExitCode { get; init; }
    public OperationProgress? Progress { get; init; }
    // Whether it got past waiting for its turn.
    public bool Began { get; init; }
    // Cancel was asked for, and Git has not stopped yet.
    public bool Canceling { get; init; }
    public bool IsOver => State is not (OperationState.Queued or OperationState.Running);
    public bool CanCancel => !IsOver && !Canceling;
}

// The one stream of what the app does to repositories. Start gives a run to report on, and everyone who shows or
// keeps operations listens to Changed, which is raised on the thread that reported.
public sealed class OperationFeed(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, OperationRun> _active = [];
    private readonly Dictionary<string, int> _repositories = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private long _last;

    public event Action<OperationEvent>? Changed;

    // The path only tells repositories apart. It is not passed on.
    public OperationRun Start(OperationKind kind, string name, string path, Action cancel)
    {
        OperationRun run;
        lock (_gate)
        {
            if (!_repositories.TryGetValue(path, out var repository))
                _repositories.Add(path, repository = _repositories.Count + 1);
            run = new(this, _clock, new(++_last, kind, name, repository, OperationState.Queued, _clock.GetLocalNow(), default), cancel);
            _active.Add(run.Latest.Id, run);
        }
        Changed?.Invoke(run.Latest);
        return run;
    }

    // Stops that operation and no other, whichever tab is open now. One that is over is left as it is.
    public void Cancel(long id)
    {
        OperationRun? run;
        lock (_gate) run = _active.GetValueOrDefault(id);
        run?.Cancel();
    }

    internal void Publish(OperationEvent change)
    {
        if (change.IsOver) lock (_gate) _active.Remove(change.Id);
        Changed?.Invoke(change);
    }
}

// One operation, from waiting for its turn to its outcome. The first outcome stays.
public sealed class OperationRun : IDisposable
{
    private readonly OperationFeed _feed;
    private readonly TimeProvider _clock;
    private readonly Action _cancel;
    private readonly Lock _gate = new();
    private long _since;

    internal OperationRun(OperationFeed feed, TimeProvider clock, OperationEvent first, Action cancel)
    {
        (_feed, _clock, _cancel, Latest) = (feed, clock, cancel, first);
        _since = clock.GetTimestamp();
    }

    public OperationEvent Latest { get; private set; }

    // Call right before the work itself. Until then, stopping it cannot have changed anything.
    public void Begin() => Change(now =>
    {
        if (now.State != OperationState.Queued) return now;
        _since = _clock.GetTimestamp();
        return now with { State = OperationState.Running, Began = true, Started = _clock.GetLocalNow() };
    });

    // A line of Git's progress. Only the step and the counts in it are kept.
    public void Report(string line)
    {
        if (OperationProgress.Parse(line) is { } progress) Change(now => now with { Progress = progress });
    }

    public void Succeed() => End(OperationState.Succeeded);
    public void Fail(OperationCause cause) => End(OperationState.Failed, cause);

    public void Fail(Exception failure) => End(OperationState.Failed, failure switch
    {
        SyncException { Kind: SyncFailure.SignIn } => OperationCause.SignIn,
        SyncException { Kind: SyncFailure.Offline } => OperationCause.Offline,
        SyncException { Kind: SyncFailure.Refused } => OperationCause.Refused,
        HostException { Problem: HostProblem.SignIn } => OperationCause.SignIn,
        HostException { Problem: HostProblem.Offline or HostProblem.Insecure or HostProblem.Unavailable } => OperationCause.Offline,
        HostException => OperationCause.Refused,
        ConflictsException => OperationCause.Conflicts,
        InterruptedException => OperationCause.Unfinished,
        RefusedException or RepositoryRefusedException or StaleDiffException => OperationCause.Changed,
        UnauthorizedAccessException => OperationCause.Access,
        GitException => OperationCause.Git,
        _ => OperationCause.Other
    }, (failure as GitException)?.ExitCode);

    // It was stopped before it finished. Unchanged says that the repository was read since and is as it was.
    public void Stop(bool unchanged = false) =>
        End(unchanged || !Latest.Began || StopsCleanly(Latest.Kind) ? OperationState.Canceled : OperationState.Uncertain);

    public void Lose() => End(OperationState.Uncertain);

    // Without an outcome by now, something nobody expected ended it.
    public void Dispose()
    {
        if (!Latest.IsOver && Latest.Began && !StopsCleanly(Latest.Kind)) Lose();
        else Fail(OperationCause.Other);
    }

    // These either clean up after themselves or change only what was last seen of a remote. The part of a pull
    // that changes the branch is never stopped.
    public static bool StopsCleanly(OperationKind kind) => kind is OperationKind.Fetch or OperationKind.Pull
        or OperationKind.Clone or OperationKind.CreateRepository or OperationKind.SaveCopy
        or OperationKind.UpdateSubmodule;

    internal void Cancel()
    {
        if (!Latest.CanCancel) return;
        Change(now => now with { Canceling = true });
        _cancel();
    }

    private void End(OperationState state, OperationCause cause = OperationCause.None, int? exitCode = null) =>
        Change(now => now with { State = state, Cause = cause, ExitCode = exitCode, Progress = null, Canceling = false });

    private void Change(Func<OperationEvent, OperationEvent> change)
    {
        OperationEvent next;
        lock (_gate)
        {
            if (Latest.IsOver || (next = change(Latest)) == Latest) return;
            Latest = next = next with { Elapsed = _clock.GetElapsedTime(_since) };
        }
        _feed.Publish(next);
    }
}
