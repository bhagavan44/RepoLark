using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Media;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal enum RefKind { Section, Folder, Branch, Remote, Tag, Submodule }

// Git lists a stash as "stash@{0}: WIP on main".
internal sealed record StashItem(string Full)
{
    private readonly int _split = Full.IndexOf(": ", StringComparison.Ordinal);
    public string Name => _split < 0 ? "" : Full[.._split];
    public string Message => _split < 0 ? Full : Full[(_split + 2)..];
    // What identifies it, whatever its position is by now.
    public StashEntry? Entry { get; init; }
    public string Title => Entry?.Title ?? Message;
    public string? Origin => Entry == null ? null : string.Join(" · ", new[]
    {
        Entry.Branch == null ? "No branch" : $"On {Entry.Branch}", RelativeTime.Format(Entry.When, DateTimeOffset.Now)
    }.OfType<string>());
}

// A local branch in the list. Comparison says how far it is from what it follows, or from the base.
internal sealed record BranchRow(string Name, string Comparison, bool IsCurrent, string? Elsewhere)
{
    // Changes reach it by review request only.
    public bool IsProtected { get; init; }
    public bool MissingUpstream { get; init; }
    public string ShortName => Name[(Name.LastIndexOf('/') + 1)..];
    public bool CanSwitch => !IsCurrent && Elsewhere == null;
    public bool ShowSwitch => !IsCurrent;
    public string ToolTip => Elsewhere == null ? Name : $"Checked out in {Elsewhere}";
    public string ReviewName => $"Review deletion of {Name}";
    public string SwitchName => $"Switch to {Name}";
    public string Tip { get; init; } = "";
    public string StartName => $"New branch from {Name}";
    public string MoreName => $"More actions for {Name}";
    public string Automation => (IsCurrent ? $"{Name}, current branch, {Comparison}" : $"{Name}, {Comparison}")
        + (IsProtected ? ", protected" : "");

    public static BranchRow Create(LocalBranch branch, BranchReport report, string? current)
    {
        var isCurrent = branch.Name == current;
        var missing = IsMissing(branch);
        var comparison = isCurrent || branch.Name == report.BaseName || report.BaseName == null
            ? AgainstUpstream(branch)
            : (missing ? $"Upstream gone · {branch.Upstream} · " : "") + Compare(branch.BaseAhead, branch.BaseBehind, report.BaseName);
        return new(branch.Name, comparison, isCurrent, isCurrent ? null : branch.Worktree)
        {
            Tip = branch.Tip, MissingUpstream = missing
        };
    }

    public static bool IsMissing(LocalBranch branch) => branch is { Upstream: not null, Ahead: null, Behind: null };

    private static string AgainstUpstream(LocalBranch branch) =>
        branch.Upstream == null ? "No upstream"
        : IsMissing(branch) ? $"Upstream gone · {branch.Upstream}"
        : branch is { Ahead: 0, Behind: 0 } ? $"Up to date with {branch.Upstream}"
        : Compare(branch.Ahead, branch.Behind, branch.Upstream);

    private static string Compare(int? ahead, int? behind, string other) => (ahead, behind) switch
    {
        (0 or null, 0 or null) => $"Level with {other}",
        (0 or null, _) => $"{behind:N0} behind {other}",
        (_, 0 or null) => $"{ahead:N0} ahead of {other}",
        _ => $"{ahead:N0} ahead, {behind:N0} behind {other}"
    };
}

internal sealed partial class RefNode(string key, string name, RefKind kind, Geometry? icon, string? toolTip = null) : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public RefKind Kind { get; } = kind;
    public Geometry? Icon { get; } = icon;
    public string ToolTip { get; } = toolTip ?? name;
    public bool IsSection => Kind == RefKind.Section;
    public bool HasIcon => Icon != null;
    public bool IsLeaf => Kind is RefKind.Branch or RefKind.Tag or RefKind.Submodule;
    public BranchRow? Local { get; init; }
    public string Automation => Local?.Automation ?? Name;
    // Where a branch made from this one starts. Null for what is not at a commit.
    public BranchStart? Start { get; init; }
    public string StartText => Kind == RefKind.Tag ? "New branch…" : "Check out…";
    public string StartName => Kind == RefKind.Tag ? $"New branch from {ToolTip}" : $"Check out {ToolTip}";
    public string? TargetText => Kind == RefKind.Tag ? Start?.Commit[..Math.Min(8, Start.Commit.Length)] : null;
    // A tag on something else than a commit can still be deleted.
    public bool HasMore => Kind == RefKind.Tag || Start != null;
    public string MoreName => $"More actions for {ToolTip}";
    public List<RefNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

internal sealed partial class RefsViewModel : ObservableObject
{
    // Expansion the user chose survives refreshes. Keys name a node's place in the tree.
    private readonly Dictionary<string, bool> _expansion = [];
    private RepositoryRefs _refs = RepositoryRefs.Empty;
    private StashItem[] _stashes = [];
    private BranchReport _report = BranchReport.Empty;
    private string? _repository;
    private bool _remember = true;

    // Every ref, whatever the filter says.
    public RepositoryRefs All => _refs;

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial string? StashQuery { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<RefNode> LocalRoots { get; private set; } = [];

    [ObservableProperty]
    public partial string? MissingText { get; private set; }

    [ObservableProperty]
    public partial bool MissingOnly { get; set; }

    partial void OnMissingOnlyChanged(bool value) => Rebuild();

    // "3 local branches are already merged into main.", or null when there are none.
    [ObservableProperty]
    public partial string? MergedText { get; private set; }

    [ObservableProperty]
    public partial string? MergedNames { get; private set; }

    // A branch can be switched to or deleted now.
    [ObservableProperty]
    public partial bool CanAct { get; set; }

    public BranchReport Report => _report;

    // Missing upstreams need individual review. Workflow stages are never cleared out.
    public IReadOnlyList<LocalBranch> Merged => _report.Merged(_refs.CurrentBranch)
        .Where(branch => !BranchRow.IsMissing(branch) && _workflow?.HasStage(branch.Name) != true).ToArray();

    private Workflow? _workflow;

    public Workflow? Workflow
    {
        get => _workflow;
        set
        {
            if (Equals(_workflow, value)) return;
            _workflow = value;
            if (_repository != null) Show();
        }
    }

    // The submodules have a list of their own.
    public bool ListsSubmodules
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (_repository != null) Rebuild();
        }
    }

    // Remotes, tags and submodules.
    [ObservableProperty]
    public partial IReadOnlyList<RefNode> Roots { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<StashItem> Stashes { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasStashes { get; private set; }

    // Empty text means there are stashes to list.
    [ObservableProperty]
    public partial string StashesEmpty { get; private set; } = "";

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

    public void Update(string repository, RepositoryRefs refs, BranchReport report)
    {
        if (_repository != repository)
        {
            _repository = repository;
            _expansion.Clear();
            MissingOnly = false;
            Query = StashQuery = null;
        }
        _refs = refs;
        _stashes = refs.Stashes.Select((s, i) => new StashItem(s) { Entry = refs.StashEntries.ElementAtOrDefault(i) }).ToArray();
        _report = report;
        Show();
    }

    private void Show()
    {
        var missing = _report.Branches.Count(BranchRow.IsMissing);
        MissingText = missing switch
        {
            0 => null,
            1 => "1 local branch has a missing upstream.",
            _ => $"{missing:N0} local branches have missing upstreams."
        };
        if (missing == 0) MissingOnly = false;
        var merged = Merged;
        MergedText = merged.Count == 0 ? null : merged.Count == 1
            ? $"1 local branch is already merged into {_report.BaseName}."
            : $"{merged.Count:N0} local branches are already merged into {_report.BaseName}.";
        MergedNames = string.Join(", ", merged.Select(b => b.Name));
        Rebuild();
        FilterStashes();
    }

    [RelayCommand]
    private void ClearQuery() => Query = null;

    [RelayCommand]
    private void ClearStashQuery() => StashQuery = null;

    partial void OnQueryChanged(string? value) => Rebuild();
    partial void OnStashQueryChanged(string? value) => FilterStashes();

    private void FilterStashes()
    {
        var query = StashQuery?.Trim() ?? "";
        HasStashes = _stashes.Length > 0;
        Stashes = query.Length == 0 ? _stashes
            : _stashes.Where(s => s.Full.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        StashesEmpty = !HasStashes ? "No stashes in this repository." : Stashes.Count == 0 ? "No stashes match the filter." : "";
    }

    private void Rebuild()
    {
        var query = Query?.Trim();
        var filtering = !string.IsNullOrEmpty(query);
        var locals = _report.Branches.Where(b => !MissingOnly || BranchRow.IsMissing(b))
            .Where(b => !filtering || b.Name.Contains(query!, StringComparison.OrdinalIgnoreCase))
            .Select(b => BranchRow.Create(b, _report, _refs.CurrentBranch) with { IsProtected = _workflow?.Protects(b.Name) == true }).ToArray();

        _remember = !filtering && !MissingOnly;
        var local = Section("local", "Local branches", RefKind.Section, null);
        AddPaths(local, "local", locals.Select(row => (row.Name, row.Name, (BranchRow?)row)));
        if (!_remember) Expand(local);
        LocalRoots = locals.Length == 0 ? [] : [local];
        _remember = !filtering;

        var remotes = Section("remotes", "Remotes", RefKind.Section, null);
        foreach (var group in _refs.RemoteBranches.GroupBy(r => r.Remote))
        {
            var remote = Section($"remotes/{group.Key}", group.Key, RefKind.Remote, Icons.Remote);
            AddPaths(remote, $"remotes/{group.Key}", group.Select(r => (r.Name, $"{r.Remote}/{r.Name}", (BranchRow?)null)));
            remotes.Children.Add(remote);
        }

        var tags = Section("tags", "Tags", RefKind.Section, null);
        foreach (var tag in _refs.Tags) tags.Children.Add(Leaf($"tags/{tag}", tag, RefKind.Tag, Icons.Tag, Start("refs/tags/" + tag)));
        var submodules = Section("submodules", "Submodules", RefKind.Section, null);
        // Without a filter, the list above the tree has them, with their state.
        foreach (var path in filtering || !ListsSubmodules ? _refs.Submodules : [])
            submodules.Children.Add(Leaf($"submodules/{path}", path, RefKind.Submodule, Icons.Submodule));

        // Leave out sections the repository does not use.
        var roots = new[] { remotes, tags, submodules }.Where(r => r.Children.Count > 0).ToArray();
        if (filtering)
        {
            roots = roots.Select(r => Filter(r, query!)).OfType<RefNode>().ToArray();
            foreach (var root in roots) Expand(root);
        }
        Roots = roots;
        NoMatches = filtering && roots.Length == 0 && locals.Length == 0;
    }

    private static void Expand(RefNode node)
    {
        node.IsExpanded = true;
        foreach (var child in node.Children) Expand(child);
    }

    // Keep a node when it or a descendant matches. A matching folder keeps its whole subtree.
    private static RefNode? Filter(RefNode node, string query)
    {
        var matches = node.IsLeaf ? node.ToolTip.Contains(query, StringComparison.OrdinalIgnoreCase)
            : !node.IsSection && node.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (matches) return node;
        var children = node.Children.Select(c => Filter(c, query)).OfType<RefNode>().ToList();
        if (children.Count == 0) return null;
        var copy = new RefNode(node.Key, node.Name, node.Kind, node.Icon, node.ToolTip);
        copy.Children.AddRange(children);
        return copy;
    }

    private RefNode Section(string key, string name, RefKind kind, Geometry? icon) =>
        Track(new RefNode(key, name, kind, icon), expanded: kind == RefKind.Section || kind == RefKind.Remote);

    private static RefNode Leaf(string key, string name, RefKind kind, Geometry icon, BranchStart? start = null) =>
        new(key, name, kind, icon) { Start = start };

    private BranchStart? Start(string reference) =>
        _refs.Commits.TryGetValue(reference, out var commit) ? new(commit, reference) : null;

    private RefNode Track(RefNode node, bool expanded)
    {
        if (!_remember) return node;
        node.IsExpanded = _expansion.GetValueOrDefault(node.Key, expanded);
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RefNode.IsExpanded)) _expansion[node.Key] = node.IsExpanded;
        };
        return node;
    }

    // Names such as feat/login become a feat folder holding login.
    private void AddPaths(RefNode parent, string prefix, IEnumerable<(string Path, string Full, BranchRow? Local)> items)
    {
        var folders = new Dictionary<string, RefNode>();
        foreach (var (path, full, local) in items)
        {
            var segments = path.Split('/');
            var owner = parent;
            var key = prefix;
            foreach (var folder in segments[..^1])
            {
                key += "/" + folder;
                if (!folders.TryGetValue(key, out var node))
                {
                    folders[key] = node = Track(new RefNode(key, folder, RefKind.Folder, Icons.Folder), expanded: local != null);
                    owner.Children.Add(node);
                }
                owner = node;
            }
            owner.Children.Add(new RefNode($"{prefix}/{path}", segments[^1], RefKind.Branch, Icons.Branch, full)
            {
                Local = local,
                Start = local == null ? Start("refs/remotes/" + full) : null
            });
        }
        // Folders first, then names, so a long list stays easy to scan.
        Sort(parent);
    }

    private static void Sort(RefNode node)
    {
        node.Children.Sort((a, b) => a.IsLeaf != b.IsLeaf ? a.IsLeaf.CompareTo(b.IsLeaf)
            : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        foreach (var child in node.Children) Sort(child);
    }
}
