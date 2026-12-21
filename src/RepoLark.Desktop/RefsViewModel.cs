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
    public bool IsCurrent { get; init; }
    public bool CanCheckout { get; init; } // A local branch other than the current one.
    public string Automation => IsCurrent ? $"{Name}, current branch" : Name;
    public List<RefNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

internal sealed partial class RefsViewModel : ObservableObject
{
    // Expansion the user chose survives refreshes. Keys name a node's place in the tree.
    private readonly Dictionary<string, bool> _expansion = [];
    private RepositoryRefs _refs = RepositoryRefs.Empty;
    private string? _repository;
    private bool _remember = true;

    // Every ref, whatever the filter says.
    public RepositoryRefs All => _refs;

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial string? StashQuery { get; set; }

    // Local branches, remotes, tags and submodules.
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

    public void Update(string repository, RepositoryRefs refs)
    {
        if (_repository != repository)
        {
            _repository = repository;
            _expansion.Clear();
            Query = StashQuery = null;
        }
        _refs = refs;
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
        HasStashes = _refs.Stashes.Count > 0;
        Stashes = _refs.Stashes.Where(s => s.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(s => new StashItem(s)).ToArray();
        StashesEmpty = !HasStashes ? "No stashes in this repository." : Stashes.Count == 0 ? "No stashes match the filter." : "";
    }

    private void Rebuild()
    {
        var query = Query?.Trim();
        var filtering = !string.IsNullOrEmpty(query);
        _remember = !filtering; // A search opens every match without changing the saved layout.
        var local = Section("local", "Local", RefKind.Section, null);
        AddPaths(local, "local", _refs.Branches.Select(b => (b, b)), isLocal: true);

        var remotes = Section("remotes", "Remotes", RefKind.Section, null);
        foreach (var group in _refs.RemoteBranches.GroupBy(r => r.Remote))
        {
            var remote = Section($"remotes/{group.Key}", group.Key, RefKind.Remote, Icons.Remote);
            AddPaths(remote, $"remotes/{group.Key}", group.Select(r => (r.Name, $"{r.Remote}/{r.Name}")));
            remotes.Children.Add(remote);
        }

        var tags = Section("tags", "Tags", RefKind.Section, null);
        foreach (var tag in _refs.Tags) tags.Children.Add(Leaf($"tags/{tag}", tag, RefKind.Tag, Icons.Tag));
        var submodules = Section("submodules", "Submodules", RefKind.Section, null);
        foreach (var path in _refs.Submodules)
            submodules.Children.Add(Leaf($"submodules/{path}", path, RefKind.Submodule, Icons.Submodule));

        // Leave out sections the repository does not use.
        var roots = new[] { local, remotes, tags, submodules }.Where(r => r.Children.Count > 0).ToArray();
        if (filtering)
        {
            roots = roots.Select(r => Filter(r, query!)).OfType<RefNode>().ToArray();
            foreach (var root in roots) Expand(root);
        }
        Roots = roots;
        NoMatches = filtering && roots.Length == 0;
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

    private static RefNode Leaf(string key, string name, RefKind kind, Geometry icon) => new(key, name, kind, icon);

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

    // Names such as feat/login become a feat folder holding login. Folders start closed,
    // except those leading to the current local branch.
    private void AddPaths(RefNode parent, string prefix, IEnumerable<(string Path, string Full)> items, bool isLocal = false)
    {
        var current = isLocal ? _refs.CurrentBranch : null;
        var folders = new Dictionary<string, RefNode>();
        foreach (var (path, full) in items)
        {
            var segments = path.Split('/');
            var owner = parent;
            var key = prefix;
            foreach (var folder in segments[..^1])
            {
                key += "/" + folder;
                if (!folders.TryGetValue(key, out var node))
                {
                    var open = current != null && $"{prefix}/{current}".StartsWith(key + "/", StringComparison.Ordinal);
                    folders[key] = node = Track(new RefNode(key, folder, RefKind.Folder, Icons.Folder), open);
                    owner.Children.Add(node);
                }
                owner = node;
            }
            owner.Children.Add(new RefNode($"{prefix}/{path}", segments[^1], RefKind.Branch, Icons.Branch, full)
            {
                IsCurrent = full == current,
                CanCheckout = isLocal && full != current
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
