using Avalonia.Media;
using RepoLark.Core;

namespace RepoLark.Desktop;

// What the versions of a file are called on screen, and the commit whose content Git LFS would have to fetch.
internal sealed record ContentNames(FileChange File, Func<ComparedPart, (string Old, string New)> Sides)
{
    public string? Commit { get; init; }
    public bool FromStash { get; init; }
}

// One version as the preview shows it. The image is held by the pair's owner, which disposes it.
internal sealed record SideLook(string Title, string? Path, string Facts)
{
    public string? Lfs { get; init; }
    // Why there is no image, in words.
    public string? Instead { get; init; }
    public IImage? Image { get; init; }
    public bool Actual { get; init; }
    public bool HasImage => Image != null;
    public string ImageName => $"{Title}: {Facts}";
    public string ScrollName => $"{ImageName}, scrolls";
    public override string ToString() => $"{ImageName}. {Lfs} {Instead}".TrimEnd();
}

internal sealed record PairLook(string? Title, SideLook Old, SideLook New, string? Change)
{
    public override string ToString() => $"{Title} {Change}".Trim();
}

// The words for two versions of a file. None of them says anything about what is in the file.
internal static class ContentText
{
    public static string Bytes(long size)
    {
        if (size < 1024) return size == 1 ? "1 byte" : $"{size:N0} bytes";
        var (value, unit) = ((double)size, -1);
        string[] units = ["KB", "MB", "GB", "TB"];
        while (value >= 1024 && unit < units.Length - 1) (value, unit) = (value / 1024, unit + 1);
        return $"{value:0.#} {units[unit]}";
    }

    public static string? Part(ComparedPart part) => part switch
    {
        ComparedPart.Staged => "Staged",
        ComparedPart.NotStaged => "Not staged",
        _ => null
    };

    // Whether there is anything here that the lines of a diff do not say.
    public static bool IsWorthShowing(FileContents contents) => contents.UsesLfs
        || contents.Pairs.Any(pair => new[] { pair.Old, pair.New }.Any(side =>
            side.State is ContentState.TooLarge || side.Content is { } content && (ImageHeader.Read(content) != null || IsBinary(content))
            || side.State is ContentState.NotInRepository or ContentState.Changing));

    // As Git decides it.
    public static bool IsBinary(ReadOnlySpan<byte> content) => content[..Math.Min(content.Length, 8000)].Contains((byte)0);

    public static ImageHeader? Header(FileVersion side) => side.Content is { } content ? ImageHeader.Read(content) : null;

    public static string Facts(FileVersion side)
    {
        if (side.State == ContentState.Absent) return "No file";
        var header = Header(side);
        var parts = new List<string>();
        if (header != null) parts.Add(header.Format);
        if (header is { HasSize: true }) parts.Add($"{header.Width:N0} × {header.Height:N0}");
        if (side.Size is { } size) parts.Add(Bytes(size));
        return parts.Count == 0 ? "Size not known" : string.Join(" · ", parts);
    }

    public static string? Lfs(FileVersion side)
    {
        var id = side.Pointer is { } pointer ? $" · {pointer.ShortOid}" : "";
        var stored = $"Stored with Git LFS{id}";
        if (side.PointerOnDisk)
            return $"{stored}. The file on disk is only the pointer. " + side.Lfs switch
            {
                LfsState.Cached or LfsState.CachedUnchecked => "Its content is in the local Git LFS folder.",
                LfsState.Damaged => "The local copy of its content does not match the pointer.",
                LfsState.FolderUnknown => "RepoLark does not look in the folder set as lfs.storage.",
                _ => "Its content is not on this computer."
            };
        return side.Lfs switch
        {
            LfsState.OnDisk => $"Stored with Git LFS when staged{id}. The content is on disk.",
            LfsState.Cached => $"{stored}. The content is in the local Git LFS folder.",
            LfsState.CachedUnchecked => $"{stored}. A copy of the right size is in the local Git LFS folder. It is too large to check here.",
            LfsState.NotCached => $"{stored}. The content is not on this computer.",
            LfsState.Damaged => $"{stored}. The local copy does not match the pointer, so it is not shown.",
            LfsState.FolderUnknown => $"{stored}. RepoLark does not look in the folder set as lfs.storage.",
            LfsState.NotUsed => "Git holds the content itself, although the attributes give this file to Git LFS.",
            _ => null
        };
    }

    // Why a version has no image. Null when the line about Git LFS has said it already.
    public static string? Instead(FileVersion side, ImageProblem problem, bool isNew, ComparedPart part)
    {
        switch (side.State)
        {
            case ContentState.Absent:
                return part == ComparedPart.Conflict ? "This side deleted the file." : isNew ? "The file was deleted." : "The file did not exist yet.";
            case ContentState.TooLarge:
                return $"Too large to show. The limit is {Bytes(FileContents.Limit)}.";
            case ContentState.NotInRepository:
                return "This version is not in the local repository. A partial clone leaves some out.";
            case ContentState.Changing:
                return "The file kept changing while it was read. Select it again.";
        }
        if (side.Content is not { } content) return null;
        if (Header(side) is not { } header)
            return content.Length == 0 ? "The file is empty." : !IsBinary(content) ? "A text file."
                : (side.Lfs == LfsState.None ? "An ordinary binary file, without Git LFS. " : "A binary file. ") + "It is not an image RepoLark can show.";
        if (header.Format == "SVG") return "RepoLark does not draw SVG images, because they can refer to other files.";
        if (!header.Drawn) return $"RepoLark cannot show {header.Format} images.";
        return problem switch
        {
            ImageProblem.NoSize => "This image is damaged: it has no valid width and height.",
            ImageProblem.TooLarge => $"This image has too many pixels to show. The limit is {ImageHeader.PixelLimit / 1_000_000} megapixels.",
            ImageProblem.Damaged => "This image is damaged and cannot be shown.",
            ImageProblem.CutShort => "This image is cut short: the end of the file is missing.",
            _ => null
        };
    }

    public static string? Change(VersionPair pair, bool? samePixels)
    {
        var (old, current) = (pair.Old, pair.New);
        if (old.State == ContentState.Absent || current.State == ContentState.Absent) return null;
        if (old.Id != null && old.Id == current.Id || old.Pointer != null && old.Pointer == current.Pointer
            || old.Content != null && current.Content != null && old.Content.AsSpan().SequenceEqual(current.Content)) return "The content is the same.";
        var parts = new List<string>();
        if (samePixels == true) parts.Add("Same pixels, different file");
        if (Header(old) is { } from && Header(current) is { } to)
        {
            if (from.Format != to.Format) parts.Add($"{from.Format} → {to.Format}");
            if (from.HasSize && to.HasSize && (from.Width, from.Height) != (to.Width, to.Height))
                parts.Add($"{from.Width:N0} × {from.Height:N0} → {to.Width:N0} × {to.Height:N0}");
        }
        if (old.Size is { } before && current.Size is { } after)
            parts.Add(before == after ? $"Same size, {Bytes(after)}"
                : $"{Bytes(before)} → {Bytes(after)} ({(after > before ? "+" : "−")}{Bytes(Math.Abs(after - before))})");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    // What the user can do about content that is not here, and the command for it. RepoLark runs none of them.
    public static (string? Advice, string? Command) Help(FileContents contents, ContentNames names)
    {
        var sides = contents.Pairs.SelectMany(pair => new[] { pair.Old, pair.New }).ToArray();
        var install = contents.LfsInstalled ? "" : "Git LFS is not installed on this computer. Install it first. ";
        if (sides.Any(side => side.Lfs == LfsState.Damaged))
            return (install + "To check the local copies, run this in a terminal:", "git lfs fsck");
        if (sides.Any(side => side.Lfs == LfsState.NotCached))
        {
            if (names.FromStash) return (install + "RepoLark downloads nothing by itself. A stash is not pushed, so no remote may have its content.", null);
            var command = names.Commit is { } commit ? $"git lfs fetch <remote> {commit[..Math.Min(12, commit.Length)]}"
                : contents.Pairs.Any(pair => pair.Part == ComparedPart.Conflict) ? "git lfs fetch <remote> <branch>" : "git lfs pull";
            return (install + "RepoLark downloads nothing by itself. To get the content, run this in a terminal:", command);
        }
        if (sides.Any(side => side.PointerOnDisk))
            return (install + "To put the content in the file, run this in a terminal:", "git lfs checkout");
        return (contents.LfsInstalled ? null : "Git LFS is not installed on this computer. Install it before you change or check out this file.", null);
    }
}
