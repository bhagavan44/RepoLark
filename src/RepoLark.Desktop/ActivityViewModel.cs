using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One operation in the activity list.
internal sealed partial class ActivityRow(OperationFeed feed, OperationEvent first) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(Detail), nameof(Advice), nameof(HasFailed), nameof(IsUncertain),
        nameof(HasSucceeded), nameof(Automation))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial OperationEvent Last { get; set; } = first;

    public string Title => OperationText.Title(Last.Kind);
    public string Name => Last.Name;
    public string State => OperationText.State(Last);
    public bool HasSucceeded => Last.State == OperationState.Succeeded;
    public bool HasFailed => Last.State == OperationState.Failed && Last.Cause != OperationCause.Skipped;
    public bool IsUncertain => Last.State == OperationState.Uncertain;
    // What to check or do next. RepoLark does none of it by itself.
    public string? Advice => OperationText.Advice(Last);
    public string CancelText => $"Cancel {Title.ToLowerInvariant()} in {Name}";
    public string Automation => string.Join(", ", new[] { Title, Name, State, Detail, Advice }.Where(part => !string.IsNullOrEmpty(part)));

    public string Detail => Last switch
    {
        { IsOver: true } => $"{Last.Started:t}, {OperationText.Elapsed(Last.Elapsed)}",
        { State: OperationState.Queued } => "Another operation comes first",
        { Progress: { } progress } => $"{OperationText.Step(progress)}, {Running}",
        _ => Running
    };

    private string Running => OperationText.Elapsed(DateTimeOffset.Now - Last.Started);

    private bool CanCancel => Last.CanCancel;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => feed.Cancel(Last.Id);

    public void Tick()
    {
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Automation));
    }
}

// What RepoLark is doing to repositories, and what it did since it started. Nothing here is saved.
internal sealed partial class ActivityViewModel(OperationFeed feed) : ObservableObject
{
    internal const int Kept = 100;

    public ObservableCollection<ActivityRow> Running { get; } = [];
    // The latest first.
    public ObservableCollection<ActivityRow> Finished { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText), nameof(ButtonName), nameof(IsRunning))]
    public partial int RunningCount { get; private set; }

    public bool IsRunning => RunningCount > 0;
    public string ButtonText => IsRunning ? $"{RunningCount:N0} running" : "Activity";
    public string ButtonName => IsRunning ? $"Activity, {ButtonText}" : ButtonText;

    [ObservableProperty]
    public partial bool HasFinished { get; private set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; } = true;

    public void Take(OperationEvent change)
    {
        var row = Running.FirstOrDefault(row => row.Last.Id == change.Id);
        if (row == null) Running.Add(row = new(feed, change));
        else row.Last = change;
        if (change.IsOver)
        {
            Running.Remove(row);
            Finished.Insert(0, row);
            if (Finished.Count > Kept) Finished.RemoveAt(Kept);
        }
        RunningCount = Running.Count;
        HasFinished = Finished.Count > 0;
        IsEmpty = !IsRunning && !HasFinished;
    }

    public void Tick()
    {
        foreach (var row in Running) row.Tick();
    }
}
