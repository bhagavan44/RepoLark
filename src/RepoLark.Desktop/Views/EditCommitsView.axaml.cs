using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A commit in the new order. One that goes into another is listed above it, set in.
internal sealed record EditRow(EditableCommit Commit, string Subject, string State, bool Member)
{
    public string Id => Commit.Commit.ShortId;
    public Thickness Indent => new(Member ? 16 : 0, 0, 0, 0);
    public string Tip => $"{Commit.Id}\n{Commit.Commit.Subject}\n{Commit.Commit.Attribution}";
    public string Automation => State.Length == 0 ? $"{Subject}, {Id}" : $"{Subject}, {Id}, {State}";
}

// Puts the latest commits in another order, combines them and edits their messages, under the repository header. What
// comes of it is shown as it changes, and nothing is written until the user says so.
public partial class EditCommitsView : UserControl
{
    // Commits that become one, the oldest first. Without a message of its own it keeps the one of the first.
    private sealed class Group(EditableCommit first)
    {
        public List<EditableCommit> Sources { get; } = [first];
        public string? Message { get; set; }
        public string Text => Message ?? Sources[0].Message;
        public string Joined => EditRules.Join(Sources.Select(commit => commit.Message));
    }

    private const string Unconfirmed = "Confirm above that commits a remote may have are changed.";

    private EditRange? _range;
    // The oldest first, as in Core. The list shows them the other way around.
    private List<Group> _groups = [];
    private string _name = "";
    private string? _cut, _stale;
    private EditForecast? _forecast;
    private bool _again, _showing;

    public EditCommitsView()
    {
        InitializeComponent();
        // Before the list takes the arrow keys, and the text box Escape.
        Order.AddHandler(KeyDownEvent, OrderKeyDown, RoutingStrategies.Tunnel);
        MessageBox.AddHandler(KeyDownEvent, MessageKeyDown, RoutingStrategies.Tunnel);
        // TextChanged comes a moment later, when a click may already have taken the old message.
        MessageBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) MessageTyped();
        };
    }

    // The order or what is combined changed, so it has to be tried again.
    internal event Action? PlanChanged;
    // Whether the user was told that a remote has commits that change, and went on.
    internal event Action<bool>? EditRequested;
    internal event Action? ReviewRequested;
    internal event Action? CloseRequested;

    // Off while Git runs. The lists stay usable.
    internal bool Ready { set => Buttons.IsEnabled = Moves.IsEnabled = MessageBox.IsEnabled = Confirm.IsEnabled = value; }

    // The plan on screen, the oldest first.
    internal IReadOnlyList<EditStep> Steps => _groups.SelectMany(group => group.Sources.Select((commit, i) =>
        new EditStep(commit.Id, i == 0 ? EditAction.Pick : EditAction.Squash, i == 0 ? group.Message : null))).ToArray();

    // Keeps the view below usable in a short window.
    internal void Fit(double height)
    {
        var compact = height < 600;
        Card.Padding = new(compact ? 12 : 16);
        Card.MaxHeight = Math.Max(240, height - 86);
        Parts.Spacing = Answers.Spacing = Rows.RowSpacing = compact ? 6 : 10;
        Problem.DetailHeight = compact ? 34 : 102;
        Now.MaxHeight = Order.MaxHeight = Math.Clamp(height - 600, 86, 240);
    }

    // Name is the branch, or HEAD when it is detached. Cut is the remote of a push of one of these commits, when nobody
    // knows how that ended. The plan on screen is kept when it is about the same commits.
    internal void Open(EditRange range, string name, string? cut)
    {
        var same = _range != null && _range.Commits.Select(commit => commit.Id).SequenceEqual(range.Commits.Select(commit => commit.Id));
        (_range, _name, _cut, _stale, _again) = (range, name, cut, null, false);
        Problem.Text = null;
        if (!same) _groups = Fresh();
        Confirm.IsChecked = false;
        Title.Text = range.Commits.Count == 1 ? $"Edit the latest commit of {name}" : $"Edit the latest {range.Commits.Count} commits of {name}";
        Body.Text = (range.Branch == null ? "HEAD is detached, so no branch moves. " : "")
            + "Git makes the commits again from the first one that changes. The commit you are on is kept: Recover lost commits lists it under Kept by RepoLark.";
        Now.ItemsSource = range.Commits.Reverse().Select(commit =>
            new EditRow(commit, commit.Commit.Subject, commit.Pushed == true ? "on a remote" : "", false)).ToArray();
        if (!same) Scroller.Offset = default;
        IsVisible = true;
        Changed(same ? (Order.SelectedItem as EditRow)?.Commit : range.Commits[0]);
    }

    internal void Forget()
    {
        (_range, _groups, _forecast) = (null, [], null);
        _showing = true;
        Now.ItemsSource = Order.ItemsSource = null;
        _showing = false;
    }

    // Stale says why what is on screen no longer counts. With again, reading it once more can help.
    internal void ShowState(string? stale, bool again)
    {
        (_stale, _again) = (stale, again);
        ShowPlan();
    }

    // Null while it is worked out.
    internal void ShowForecast(EditForecast? forecast)
    {
        _forecast = forecast;
        ShowPlan();
    }

    private List<Group> Fresh() => _range!.Commits.Select(commit => new Group(commit)).ToList();

    private Group? Selected => Order.SelectedItem is EditRow row ? _groups.First(group => group.Sources.Contains(row.Commit)) : null;

    // Another order: lists it, keeps the commit selected and asks for it to be tried.
    private void Changed(EditableCommit? selected)
    {
        _forecast = null;
        ShowRows(selected);
        ShowMessage();
        PlanChanged?.Invoke();
        ShowPlan();
    }

    private void ShowRows(EditableCommit? selected)
    {
        var valid = EditRules.Blocked(_range!, Steps) is null or EditRules.Unchanged;
        var plan = valid ? EditRules.Plan(_range!, Steps) : null;
        var rows = _groups.SelectMany((group, at) => group.Sources.Select((commit, i) => new EditRow(commit,
            i > 0 ? commit.Commit.Subject : EditRules.Clean(group.Text).Split('\n')[0],
            (i > 0 ? "into the one below" : plan == null ? "" : plan[at].Unchanged ? "stays the same" : group.Sources.Count > 1 ? "combined" : "new ID")
                + (commit.Pushed == true ? " · on a remote" : ""), i > 0))).Reverse().ToArray();
        if (Order.ItemsSource is EditRow[] now && now.SequenceEqual(rows)) return;
        var focused = Order.IsKeyboardFocusWithin;
        _showing = true;
        Order.ItemsSource = rows;
        Order.SelectedItem = rows.FirstOrDefault(row => row.Commit == selected) ?? rows[^1];
        _showing = false;
        Order.ScrollIntoView(Order.SelectedIndex);
        if (!focused) return;
        // The row that had the focus is gone.
        UpdateLayout();
        (Order.ContainerFromIndex(Order.SelectedIndex) ?? Order).Focus(NavigationMethod.Directional);
    }

    private void ShowMessage()
    {
        if (Selected is not { } group) return;
        _showing = true;
        MessageTitle.Text = group.Sources.Count > 1 ? $"Message of the {group.Sources.Count} combined commits" : $"Message of {group.Sources[0].Commit.ShortId}";
        MessageBox.Text = group.Text;
        _showing = false;
        var at = _groups.IndexOf(group);
        Up.IsEnabled = at < _groups.Count - 1;
        Down.IsEnabled = Combine.IsEnabled = at > 0;
        Separate.IsEnabled = group.Sources.Count > 1;
    }

    private void ShowPlan()
    {
        if (_range is not { } range) return;
        var reason = EditRules.Blocked(range, Steps);
        var plan = reason is null or EditRules.Unchanged ? EditRules.Plan(range, Steps) : [];
        var changed = EditRules.Changed(plan);
        var facts = new List<RefFact> { new("Stands on", range.Base is { } basis ? $"{basis.ShortId} · {basis.Subject}, which stays" : "Nothing: this starts with the first commit of the repository") };
        if (changed.Count > 0)
        {
            var stay = plan.Count(commit => commit.Unchanged);
            facts.Add(new("Result", (plan.Count == range.Commits.Count ? $"Still {Count(plan.Count, "commit", "commits")}. " : $"{range.Commits.Count:N0} commits become {plan.Count:N0}. ")
                + (stay == 0 ? "All get new IDs." : $"The first {(stay == 1 ? "one stays" : $"{stay:N0} stay")} the same, and all after {plan[stay - 1].Sources[0].Commit.ShortId} get new IDs.")));
            facts.Add(new("Conflicts", reason != null || _forecast?.Blocked != null ? "Not tried" : _forecast switch
            {
                null => "Trying it…",
                { Known: false } => "Not known, as this version of Git cannot try it. You can resolve them under Changes, or abort.",
                { Conflict: { } first } => $"{first.ShortId} · {first.Subject} conflicts in {MergeRules.Names(_forecast.Files)}. Git stops there for you to resolve it under Changes, or abort. What comes after it is not known.",
                { FilesDiffer: true } => "None expected, but the files at the end would not be what they are now.",
                _ => "None expected, and the files at the end are what they are now."
            }));
            if (plan.Any(commit => commit.Sources.Select(source => source.Identity.Split('\n')[0]).Distinct().Count() > 1))
                facts.Add(new("Author", "A combined commit keeps only the author of its oldest commit."));
            var signed = changed.Count(commit => commit.Signed);
            if (range.Signs) facts.Add(new("Signatures", "The new commits are signed by you, as Git is set up."));
            else if (signed > 0) facts.Add(new("Signatures", $"{Count(signed, "commit loses its signature", "commits lose their signatures")}, as Git is not set to sign."));
            var left = range.Refs.Where(found => changed.Any(commit => commit.Id == found.Commit)).Select(found => $"{(found.IsTag ? "tag" : "branch")} {found.Name}").ToArray();
            if (left.Length > 0) facts.Add(new("Stay behind", $"On the old commits: {MergeRules.Names(left)}"));
        }
        // An unchanged list is left alone, so that it does not blink with every letter.
        if (Facts.ItemsSource is not RefFact[] shown || !shown.SequenceEqual(facts)) Facts.ItemsSource = facts.ToArray();

        var pushed = changed.Count(commit => commit.Pushed == true);
        var warned = Shared.IsVisible;
        Shared.IsVisible = changed.Any(commit => commit.Pushed != false) || _cut != null && changed.Count > 0;
        if (warned && !Shared.IsVisible) Confirm.IsChecked = false;
        SharedText.Text = (pushed > 0 ? $"A remote had {(pushed == changed.Count ? changed.Count == 1 ? "the commit that changes" : "all commits that change" : $"{pushed:N0} of the {changed.Count:N0} commits that change")} at the last fetch."
                : _cut != null ? $"The last push to {_cut} was cut off, so it may have commits that change." : "Git could not tell whether a remote has the commits that change.")
            + $" Others may build on them. A normal push of {_name} is refused afterwards, and a pull brings the old ones back. RepoLark does not force a push for you.";

        var blocked = _stale ?? reason ?? _forecast?.Blocked;
        // The warning can be scrolled out of sight in a short window, so the answers say what they wait for.
        if (blocked == null && Shared.IsVisible && Confirm.IsChecked != true) blocked = Unconfirmed;
        Blocked.Text = blocked;
        Blocked.IsVisible = blocked != null;
        Blocked.Classes.Set("hint", blocked is EditRules.Unchanged or Unconfirmed);
        Again.IsVisible = _again;
        Apply.IsEnabled = blocked == null;
    }

    private static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";

    private void RowSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_showing) ShowMessage();
    }

    private void MessageTyped()
    {
        if (_showing || Selected is not { } group || (MessageBox.Text ?? "") == group.Text) return;
        var text = MessageBox.Text ?? "";
        group.Message = text == group.Sources[0].Message ? null : text;
        ShowRows((Order.SelectedItem as EditRow)?.Commit);
        ShowPlan();
        // Words change no file, but this can be the first thing there is to try.
        if (_forecast == null) PlanChanged?.Invoke();
    }

    // Later in the history is further up in the list.
    private void Move(int by)
    {
        if (Selected is not { } group || !Moves.IsEnabled) return;
        var (at, commit) = (_groups.IndexOf(group), ((EditRow)Order.SelectedItem!).Commit);
        if (at + by < 0 || at + by >= _groups.Count) return;
        _groups.RemoveAt(at);
        _groups.Insert(at + by, group);
        Changed(commit);
    }

    private void UpClicked(object? sender, RoutedEventArgs e) => Move(1);
    private void DownClicked(object? sender, RoutedEventArgs e) => Move(-1);

    private void CombineClicked(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } group || _groups.IndexOf(group) is not (> 0 and var at)) return;
        var (below, commit) = (_groups[at - 1], ((EditRow)Order.SelectedItem!).Commit);
        below.Message = EditRules.Join([below.Text, group.Text]);
        below.Sources.AddRange(group.Sources);
        _groups.RemoveAt(at);
        Changed(commit);
    }

    private void SeparateClicked(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { Sources.Count: > 1 } group || Order.SelectedItem is not EditRow { Commit: var commit }) return;
        // What was typed for all of them stays with those that remain.
        var typed = group.Message == group.Joined ? null : group.Message;
        var first = group.Sources[0] == commit;
        group.Sources.Remove(commit);
        group.Message = typed ?? (group.Sources.Count > 1 ? group.Joined : null);
        _groups.Insert(_groups.IndexOf(group) + (first ? 0 : 1), new(commit));
        Changed(commit);
    }

    private void RestartClicked(object? sender, RoutedEventArgs e)
    {
        var commit = (Order.SelectedItem as EditRow)?.Commit;
        _groups = Fresh();
        Changed(commit);
    }

    private void OrderKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Up or Key.Down)) return;
        Move(e.Key == Key.Up ? 1 : -1);
        e.Handled = true;
    }

    // Escape leaves the text, and only then the whole edit.
    private void MessageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        (Order.ContainerFromIndex(Order.SelectedIndex) ?? Order).Focus(NavigationMethod.Tab);
        e.Handled = true;
    }

    private void ConfirmChanged(object? sender, RoutedEventArgs e) => ShowPlan();
    private void ApplyClicked(object? sender, RoutedEventArgs e) => EditRequested?.Invoke(Shared.IsVisible && Confirm.IsChecked == true);
    private void AgainClicked(object? sender, RoutedEventArgs e) => ReviewRequested?.Invoke();
    private void CancelClicked(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // Escape closes it from any of its controls.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        CloseRequested?.Invoke();
        e.Handled = true;
    }
}
