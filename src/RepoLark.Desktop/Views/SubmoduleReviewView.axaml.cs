using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// One submodule in the review, and how its update went.
internal sealed partial class SubmoduleItem(SubmodulePlan plan) : ObservableObject
{
    public SubmodulePlan Plan { get; } = plan;
    public string Path { get; } = new(plan.Submodule.Path.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
    public string? Blocked => Plan.Blocked;
    public string ChooseName => $"Update {Path}";
    public IReadOnlyList<RefFact> Facts { get; } = Describe(plan);

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose), nameof(ShowsFacts))]
    public partial bool IsLocked { get; set; }

    // Waiting, how far it is, or how it ended. Null before anything started.
    [ObservableProperty]
    public partial string? Outcome { get; set; }

    [ObservableProperty]
    public partial string? Failure { get; set; }

    [ObservableProperty]
    public partial string? FailureDetail { get; set; }

    public bool CanChoose => Blocked == null && !IsLocked;
    public bool ShowsFacts => !IsLocked;
    // It was asked for and is not done, so it can be tried again.
    public bool IsUnfinished { get; set; }

    private static RefFact[] Describe(SubmodulePlan plan)
    {
        var submodule = plan.Submodule;
        var facts = new List<RefFact>();
        if (submodule.Recorded != null) facts.Add(new("Recorded", SubmoduleText.Recorded(submodule)));
        facts.Add(new("Now", submodule.Place.Kind == SubmodulePlaceKind.Repository && submodule.Recorded != null
            ? $"{SubmoduleText.Here(submodule)}. {SubmoduleText.Standing(submodule)}." : SubmoduleText.Here(submodule)));
        if (plan.Contacts is { } contacts)
            facts.Add(new("Network", $"{(plan.IsNew ? "Clones" : "Fetches")} from {SubmoduleText.Address(contacts, plan.IsPlain)}"));
        else if (plan.Blocked == null) facts.Add(new("Network", "Not needed. The recorded commit is here already."));
        if (plan.Listed is { } listed && (plan.Differs || plan.Contacts == null)) facts.Add(new(".gitmodules", SubmoduleText.Address(listed)));
        if (plan.Configured is { } configured && plan.Differs) facts.Add(new(".git/config", SubmoduleText.Address(configured)));
        if (plan.Remote is { } remote && plan.Differs) facts.Add(new("Its remote", SubmoduleText.Address(remote)));
        if (plan.Differs)
            facts.Add(new("Addresses", $"These are not the same. {(plan.Contacts == null ? "None is contacted now" : "Only the one after Network is used")}, "
                + "and none is changed. Run git submodule sync in a terminal to take over the one in .gitmodules."));
        if (plan.Blocked != null) return [.. facts];
        if (plan.Stranded is { } stranded)
            facts.Add(new("Left behind", $"{(stranded.Count == 1 ? "1 commit is" : $"{stranded.Count:N0} commits are")} on no branch, up to {stranded.Tip.ShortId} {stranded.Tip.Subject}. "
                + $"RepoLark keeps {(stranded.Count == 1 ? "it" : "them")} in the submodule first: see Recover lost commits there."));
        else if (submodule.Place.Branch is { } branch)
            facts.Add(new("Left behind", $"{branch} stays at {SubmoduleText.Short(submodule.Place.Commit)}, and the submodule is on no branch afterwards."));
        else if (submodule.Work?.Ahead > 0) facts.Add(new("Left behind", $"It moves back from {SubmoduleText.Short(submodule.Place.Commit)}, which a branch or tag in it still has."));
        if (plan.OtherWay is { } other) facts.Add(new("Setting", $"Its update setting is “{other}”. RepoLark only checks out the recorded commit."));
        return [.. facts];
    }
}

// The last look before submodules are cloned or moved, and then how each of them went, under the repository header.
public partial class SubmoduleReviewView : UserControl
{
    private IReadOnlyList<SubmoduleItem> _items = [];
    private bool _ready, _outdated, _running, _ended;
    private Control? _opener;

    public SubmoduleReviewView() => InitializeComponent();

    internal event Action<IReadOnlyList<SubmoduleItem>>? Accepted;
    // These are to be looked at again, with none of them started.
    internal event Action<IReadOnlyList<string>>? ReviewRequested;
    internal event Action? StopOneRequested;
    internal event Action? StopAllRequested;

    // Off while Git runs.
    internal bool Ready
    {
        set
        {
            _ready = value;
            Check();
        }
    }

    internal bool IsRunning => _running;
    internal IReadOnlyList<SubmoduleItem> Shown => _items;
    private SubmoduleItem[] Chosen => _items.Where(item => item is { IsChosen: true, Blocked: null }).ToArray();
    private string[] Unfinished => _items.Where(item => item.IsUnfinished).Select(item => item.Plan.Submodule.Path).ToArray();

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Parts.Spacing = compact ? 6 : 10;
        Scroller.MaxHeight = Math.Clamp(height - 360, 84, 380);
    }

    internal void Open(IReadOnlyList<SubmodulePlan> plans, Control? opener)
    {
        foreach (var item in _items) item.PropertyChanged -= ItemChanged;
        (_items, _opener, _outdated, _running, _ended) = (plans.Select(plan => new SubmoduleItem(plan)).ToArray(), opener, false, false, false);
        foreach (var item in _items)
        {
            // One was asked for by name. Of several, the user says which.
            item.IsChosen = plans.Count == 1 && item.Blocked == null;
            item.PropertyChanged += ItemChanged;
        }
        Items.ItemsSource = _items;
        Confirm.IsChecked = false;
        Title.Text = plans.Count == 1 ? $"Update the submodule {_items[0].Path}?" : "Update submodules";
        Body.Text = "Each one you tick is checked out at the commit that this repository records. Git may run filters and hooks for it. "
            + "This repository's index stays as it is, and submodules inside a submodule are left alone.";
        IsVisible = true;
        Check();
        UpdateLayout(); // The first time, the button is not on screen to take the focus until then.
        Scroller.Offset = default;
        // The safe answer has the focus.
        Cancel.Focus(NavigationMethod.Tab);
    }

    // What was shown is out of date.
    internal void Outdate()
    {
        if (_running || _ended) return;
        _outdated = true;
        Check();
    }

    internal void Begin(IReadOnlyList<SubmoduleItem> chosen)
    {
        _running = true;
        foreach (var item in _items)
        {
            item.IsLocked = true;
            if (!chosen.Contains(item)) item.IsChosen = false;
            else (item.Outcome, item.IsUnfinished) = ("Waiting", true);
        }
        Title.Text = chosen.Count == 1 ? $"Updating {chosen[0].Path}" : $"Updating {chosen.Count:N0} submodules";
        Check();
        UpdateLayout();
        StopOne.Focus(NavigationMethod.Tab);
    }

    // Scrolls to the one that matters now.
    internal void Reveal(SubmoduleItem item)
    {
        UpdateLayout();
        if (Items.ContainerFromItem(item) is not { } row) return;
        Scroller.Offset = new(0, row.Bounds.Y);
    }

    internal void Finish()
    {
        var focused = IsKeyboardFocusWithin;
        (_running, _ended) = (false, true);
        var asked = _items.Where(item => item.Outcome != null || item.Failure != null).ToArray();
        var done = asked.Count(item => !item.IsUnfinished);
        Title.Text = done == asked.Length ? done == 1 ? $"Updated {asked[0].Path}" : $"Updated {done:N0} submodules"
            : $"Updated {done:N0} of {asked.Length:N0} submodule{(asked.Length == 1 ? "" : "s")}";
        Check();
        if (asked.FirstOrDefault(item => item.IsUnfinished) is { } failed) Reveal(failed);
        UpdateLayout();
        if (focused) Cancel.Focus(NavigationMethod.Tab);
    }

    internal void Close()
    {
        if (!IsVisible || _running) return;
        foreach (var item in _items) item.PropertyChanged -= ItemChanged;
        Items.ItemsSource = _items = [];
        IsVisible = false;
    }

    private void ItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SubmoduleItem.IsChosen) || _running || _ended) return;
        Confirm.IsChecked = false; // Another address can be among them now.
        Check();
    }

    private void Check()
    {
        var chosen = Chosen;
        var reviewing = !_running && !_ended;
        var possible = reviewing && !_outdated && _items.Any(item => item.Blocked == null);
        var differs = chosen.Any(item => item.Plan.Differs);
        var plain = chosen.Any(item => item.Plan.IsPlain);
        Body.IsVisible = possible;
        Outdated.IsVisible = _outdated && reviewing;
        Confirm.IsVisible = possible && (differs || plain);
        Confirm.IsEnabled = _ready;
        ConfirmText.Text = (differs, plain) switch
        {
            (true, true) => "Go on although the addresses differ, and although the connection is not encrypted",
            (_, true) => "Go on although the connection is not encrypted",
            _ => "Go on although the addresses differ"
        };
        Accept.IsVisible = possible;
        Accept.Content = chosen.Length == 1 ? "Update 1 submodule" : $"Update {chosen.Length:N0} submodules";
        Accept.IsEnabled = _ready && chosen.Length > 0 && (!Confirm.IsVisible || Confirm.IsChecked == true);
        Again.IsVisible = reviewing && !possible || _ended && Unfinished.Length > 0;
        Again.Content = _ended ? "Try failed ones again…" : "Review again";
        Again.IsEnabled = _ready;
        StopOne.IsVisible = _running;
        StopAll.IsVisible = _running && _items.Count(item => item.Outcome != null) > 1;
        Cancel.IsVisible = !_running;
        Cancel.Content = possible ? "Cancel" : "Close";
    }

    private void ConfirmChanged(object? sender, RoutedEventArgs e) => Check();

    private void AcceptClicked(object? sender, RoutedEventArgs e)
    {
        Check();
        if (Accept is { IsEnabled: true, IsVisible: true }) Accepted?.Invoke(Chosen);
    }

    private void AgainClicked(object? sender, RoutedEventArgs e) =>
        ReviewRequested?.Invoke(_ended ? Unfinished : _items.Select(item => item.Plan.Submodule.Path).ToArray());

    private void StopOneClicked(object? sender, RoutedEventArgs e) => StopOneRequested?.Invoke();

    private void StopAllClicked(object? sender, RoutedEventArgs e) => StopAllRequested?.Invoke();

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        if (_running) return;
        Close();
        if (_opener is { IsEffectivelyVisible: true } opener) opener.Focus(NavigationMethod.Tab);
    }

    // Escape closes it from any of its controls, but does not stop what is running.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || _running) return;
        CancelClicked(this, e);
        e.Handled = true;
    }
}
