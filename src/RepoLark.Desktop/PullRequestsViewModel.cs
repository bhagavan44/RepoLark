using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal sealed partial class PullRequestRow(PullRequest request) : ObservableObject
{
    public PullRequest Request { get; } = request;
    public string Title => Request.Title.Length > 0 ? Request.Title : "No title";
    public string Number => $"#{Request.Number}";
    // A fork is named, as its branch can have the name of one here.
    public string Origin
    {
        get
        {
            var from = Request.Source == null ? "a deleted repository" : Request.Source.IsSame(Request.Repository) ? "" : Request.Source.Path + ":";
            var branch = Request.Source == null ? from : from + Request.SourceBranch;
            return $"{Request.Author} · {branch} → {Request.TargetBranch}";
        }
    }
    public bool IsDraft => Request.IsDraft;
    public string OpenName => $"Open pull request {Number}, {Title}";
    public string ChecksName => $"{ChecksText}. Open the checks of {Number}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Review), nameof(ChecksText), nameof(ChecksName), nameof(Passed), nameof(Failed), nameof(Running), nameof(Approved), nameof(Asked), nameof(Policies))]
    public partial PullRequestState? State { get; set; }

    public string? Reviewers => Request.Reviewers is not { Count: > 0 } people ? null
        : "Reviewers: " + string.Join(", ", people.Select(person => $"{person.Name}{(person.IsRequired ? " (required)" : "")} {person.Vote switch
        {
            ReviewerVote.Approved => "approved",
            ReviewerVote.WaitsForAuthor => "waits for the author",
            ReviewerVote.Rejected => "rejected",
            ReviewerVote.Declined => "declined",
            _ => "has not voted"
        }}"));

    public IReadOnlyList<PolicyRow> Policies => State?.Policies?.Select(policy => new PolicyRow(Request, policy)).ToArray() ?? [];

    public string? Review => State?.Review switch
    {
        ReviewState.Waiting => "Waiting for review",
        ReviewState.Approved => "Approved",
        ReviewState.ChangesRequested => "Changes requested",
        ReviewState.Unknown => "Review not known",
        _ => null
    };

    public string ChecksText => State?.Checks switch
    {
        CheckState.None => "No checks",
        CheckState.Running => "Checks running",
        CheckState.Passed => "Checks passed",
        CheckState.Failed => "Checks failed",
        CheckState.Unknown => "Checks not known",
        _ => "Checks"
    };

    public bool Passed => State?.Checks == CheckState.Passed;
    public bool Failed => State?.Checks == CheckState.Failed;
    public bool Running => State?.Checks == CheckState.Running;
    public bool Approved => State?.Review == ReviewState.Approved;
    public bool Asked => State?.Review == ReviewState.ChangesRequested;
}

// A policy of the target branch, or a pipeline.
internal sealed class PolicyRow(PullRequest request, PullRequestPolicy policy)
{
    public string Text { get; } = $"{policy.Name}{(policy.IsRequired ? "" : " (optional)")}: " + policy.State switch
    {
        CheckState.Passed => "passed",
        CheckState.Failed => "failed",
        CheckState.Running => "waiting",
        _ => "not known"
    };
    public Uri? Page { get; } = policy.Build is { } build ? request.Repository.BuildPage(build) : null;
    public bool HasPage => Page != null;
    public bool HasNoPage => Page == null;
    public string OpenName => $"{Text}. Open the pipeline run of #{request.Number}";
    public bool Passed => policy.State == CheckState.Passed;
    public bool Failed => policy.State == CheckState.Failed;
}

// The open pull requests of one repository on a host. Only what was asked for is in here.
internal sealed partial class PullRequestsViewModel : ObservableObject
{
    public ObservableCollection<PullRequestRow> Rows { get; } = [];
    public ObservableCollection<HostedRepository> Repositories { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRead), nameof(Hint))]
    public partial HostedRepository? Chosen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore), nameof(CanRead), nameof(Hint))]
    public partial bool IsReading { get; set; }

    // Whether a list was read since the last change of repository or account.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadText), nameof(Hint))]
    public partial bool IsRead { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    public partial string? Next { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(Hint))]
    public partial string? Problem { get; set; }

    [ObservableProperty]
    public partial bool NeedsSettings { get; set; }

    // Why the states of the rows were not all read.
    [ObservableProperty]
    public partial string? Note { get; set; }

    public bool HasProblem => Problem != null;
    public bool CanRead => !IsReading && Chosen != null;
    public bool CanLoadMore => Next != null && !IsReading;
    public string ReadText => IsRead ? "Read again" : "Read pull requests";
    public string? Hint => Rows.Count > 0 || HasProblem ? null
        : Chosen == null && Repositories.Count > 1 ? "The remotes lead to several repositories. Choose the one to show."
        : IsReading ? "Reading pull requests…"
        : IsRead ? "There are no open pull requests."
        : "RepoLark asks the host only when you open this view or press Read pull requests.";

    public void Add(IEnumerable<PullRequest> requests)
    {
        // One that was opened meanwhile moves the others to the next page.
        foreach (var request in requests)
            if (Rows.All(row => row.Request.Number != request.Number)) Rows.Add(new(request));
        OnPropertyChanged(nameof(Hint));
    }

    public void Clear()
    {
        Rows.Clear();
        (Next, Problem, Note, NeedsSettings, IsRead) = (null, null, null, false, false);
        OnPropertyChanged(nameof(Hint));
    }
}
