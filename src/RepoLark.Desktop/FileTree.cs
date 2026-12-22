using Avalonia;
using Avalonia.Collections;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RepoLark.Core;

namespace RepoLark.Desktop;

// A folder line in the tree view of a file list.
internal sealed partial class FolderRow(string path, string name, int depth) : ObservableObject
{
    public const int Step = 16; // Indent of each level.

    public string Path { get; } = path;
    public string Name { get; } = name;
    public int Depth { get; } = depth;
    public Thickness Indent => new(Depth * Step, 0, 0, 0);
    public Geometry Chevron => IsExpanded ? Icons.ChevronDown : Icons.ChevronRight;
    public string Automation => $"{Name} folder, {(IsExpanded ? "expanded" : "collapsed")}";
    public List<object> Children { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chevron), nameof(Automation))]
    public partial bool IsExpanded { get; set; }
}

// The rows of a file list: the files themselves, or the files under their folders.
internal sealed class FileRows : AvaloniaList<object>
{
    private readonly IReadOnlyList<ChangeEntry> _files;
    private readonly ISet<string> _collapsed;

    private FileRows(IEnumerable<object> rows, IReadOnlyList<ChangeEntry> files, ISet<string> collapsed) : base(rows) =>
        (_files, _collapsed) = (files, collapsed);

    public FileRows() : this([], [], new HashSet<string>())
    {
    }

    // Folders in collapsed start closed, and the set follows what the user opens and closes.
    public static FileRows Create(IReadOnlyList<ChangeEntry> files, bool asTree, ISet<string> collapsed)
    {
        if (!asTree) return new(files, files, collapsed);
        var paths = files.Select(file => (File: file, Path: file.File.Path.TrimEnd('/').Split('/'))).ToArray();
        return new(Visible(Level(paths, 0, 0, collapsed)), files, collapsed);
    }

    public void Toggle(FolderRow folder)
    {
        var at = IndexOf(folder) + 1;
        if (at == 0) return;
        folder.IsExpanded = !folder.IsExpanded;
        if (folder.IsExpanded)
        {
            _collapsed.Remove(folder.Path);
            InsertRange(at, Visible(folder.Children).ToArray());
            return;
        }
        _collapsed.Add(folder.Path);
        var end = at;
        while (end < Count && DepthOf(this[end]) > folder.Depth) end++;
        if (end > at) RemoveRange(at, end - at);
    }

    // The row of a file, or null while a closed folder hides it.
    public ChangeEntry? Find(FileChange file) => this.OfType<ChangeEntry>().FirstOrDefault(entry => entry.File == file);

    // True for a listed file, also one inside a closed folder.
    public bool Lists(FileChange file) => _files.Any(entry => entry.File == file);

    private static int DepthOf(object row) => row is FolderRow folder ? folder.Depth : ((ChangeEntry)row).Depth;

    private static IEnumerable<object> Visible(IEnumerable<object> rows) =>
        rows.SelectMany(row => row is FolderRow { IsExpanded: true } folder ? [row, .. Visible(folder.Children)] : new[] { row });

    // Folders first, then files, each by name.
    private static IEnumerable<object> Level(IReadOnlyList<(ChangeEntry File, string[] Path)> files, int level, int depth,
        ISet<string> collapsed)
    {
        var folders = files.Where(f => f.Path.Length > level + 1).GroupBy(f => f.Path[level])
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var group in folders)
        {
            var members = group.ToArray();
            var last = level;
            // A folder that holds only another folder shares its line with it.
            while (members.All(f => f.Path.Length > last + 2) && members.Select(f => f.Path[last + 1]).Distinct().Count() == 1) last++;
            var path = members[0].Path;
            var folder = new FolderRow(string.Join('/', path[..(last + 1)]), string.Join('/', path[level..(last + 1)]), depth);
            folder.IsExpanded = !collapsed.Contains(folder.Path);
            folder.Children.AddRange(Level(members, last + 1, depth + 1, collapsed));
            yield return folder;
        }
        foreach (var (file, _) in files.Where(f => f.Path.Length == level + 1)
                     .OrderBy(f => f.Path[level], StringComparer.OrdinalIgnoreCase))
            yield return file with { InTree = true, Depth = depth };
    }
}
