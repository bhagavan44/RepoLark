using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media;
using RepoLark.Core;

namespace RepoLark.Desktop;

internal enum RefKind { Section, Folder, Branch, Remote, Tag, Stash, Submodule }

internal sealed partial class RefNode(string key, string name, RefKind kind, Geometry? icon, bool current = false,
    string? toolTip = null) : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public RefKind Kind { get; } = kind;
    public Geometry? Icon { get; } = icon;
    public bool IsCurrent { get; } = current;
    public string ToolTip { get; } = toolTip ?? name;
    public bool IsSection => Kind == RefKind.Section;
    public bool ShowIcon => Icon != null && !IsCurrent;
    public bool IsLeaf => Kind is RefKind.Branch or RefKind.Tag or RefKind.Stash or RefKind.Submodule;
    public List<RefNode> Children { get; } = [];
    public string Automation => IsCurrent ? $"{Name}, current branch" : Name;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

internal sealed partial class SidebarViewModel : ObservableObject
{
    // Expansion the user chose survives refreshes. Keys name a node's place in the tree.
    private readonly Dictionary<string, bool> _expansion = [];
    private RepositoryRefs _refs = RepositoryRefs.Empty;
    private string? _repository;
    private bool _remember = true;

    [ObservableProperty]
    public partial string? Query { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<RefNode> Roots { get; private set; } = [];

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

    public void Update(string repository, RepositoryRefs refs)
    {
        if (_repository != repository)
        {
            _repository = repository;
            _expansion.Clear();
            Query = null;
        }
        _refs = refs;
        Rebuild();
    }

    partial void OnQueryChanged(string? value) => Rebuild();

    private void Rebuild()
    {
        var query = Query?.Trim();
        var filtering = !string.IsNullOrEmpty(query);
        _remember = !filtering; // A search opens every match without changing the saved layout.
        var branches = Section("branches", "Branches", RefKind.Section, null);
        AddPaths(branches, "branches", _refs.Branches.Select(b => (b, b)), RefKind.Branch, Icons.Branch, expandFolders: true,
            current: _refs.CurrentBranch);

        var remotes = Section("remotes", "Remotes", RefKind.Section, null);
        foreach (var group in _refs.RemoteBranches.GroupBy(r => r.Remote))
        {
            var remote = Section($"remotes/{group.Key}", group.Key, RefKind.Remote, Icons.Remote);
            AddPaths(remote, $"remotes/{group.Key}", group.Select(r => (r.Name, $"{r.Remote}/{r.Name}")), RefKind.Branch,
                Icons.Branch, expandFolders: false, current: null);
            remotes.Children.Add(remote);
        }

        var tags = Section("tags", "Tags", RefKind.Section, null);
        foreach (var tag in _refs.Tags) tags.Children.Add(Leaf($"tags/{tag}", tag, RefKind.Tag, Icons.Tag));
        var stashes = Section("stashes", "Stashes", RefKind.Section, null);
        foreach (var stash in _refs.Stashes) stashes.Children.Add(Leaf($"stashes/{stash}", stash, RefKind.Stash, Icons.Stash));
        var submodules = Section("submodules", "Submodules", RefKind.Section, null);
        foreach (var path in _refs.Submodules)
            submodules.Children.Add(Leaf($"submodules/{path}", path, RefKind.Submodule, Icons.Submodule));

        var roots = new[] { branches, remotes, tags, stashes, submodules };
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
        var copy = new RefNode(node.Key, node.Name, node.Kind, node.Icon, node.IsCurrent, node.ToolTip);
        copy.Children.AddRange(children);
        return copy;
    }

    private RefNode Section(string key, string name, RefKind kind, Geometry? icon) =>
        Track(new RefNode(key, name, kind, icon), expanded: kind == RefKind.Section || kind == RefKind.Remote);

    private RefNode Leaf(string key, string name, RefKind kind, Geometry icon, bool current = false, string? toolTip = null) =>
        new(key, name, kind, icon, current, toolTip);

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
    private void AddPaths(RefNode parent, string prefix, IEnumerable<(string Path, string Full)> items, RefKind kind,
        Geometry icon, bool expandFolders, string? current)
    {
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
                    folders[key] = node = Track(new RefNode(key, folder, RefKind.Folder, Icons.Folder), expandFolders);
                    owner.Children.Add(node);
                }
                owner = node;
            }
            owner.Children.Add(Leaf($"{prefix}/{path}", segments[^1], kind, icon, path == current, full));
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
