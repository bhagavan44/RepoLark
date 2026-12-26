using System.Security.Cryptography;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Git;

// Reading a conflicted text file for resolving it by lines, and saving the result. The merge is Git's own, made again
// from the sides in the index, so what it merged without a conflict is what Git merges.
public sealed partial class GitWriter : IConflictTextEditor
{
    private const string Instead = "Keep one side, or use Open in editor.";

    // Fails on anything it could not write back byte for byte, and keeps a byte order mark as a character.
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public Task<ConflictText> OpenConflictAsync(Repository trustedRoot, string path, CancellationToken token) =>
        Task.Run(async () =>
        {
            var (state, stages, resolved) = await ConflictedAsync(trustedRoot, path, token);
            if (resolved) throw new RefusedException($"{path} is already resolved. Choose Undo choice first.");
            if (stages.Values.Any(stage => stage.Mode == Submodule))
                throw new RefusedException($"{path} is a submodule. Resolve it with Git.");
            if (stages.Values.Any(stage => stage.Mode == "120000"))
                throw new RefusedException($"{path} is a link, which has no lines to merge. Keep one side.");
            if (!stages.TryGetValue(2, out var oursStage) || !stages.TryGetValue(3, out var theirsStage))
                throw new RefusedException($"Only one side still has {path}, so there are no lines to choose between. Keep the file or its deletion.");
            var size = await MarkerSizeAsync(trustedRoot, path, token);
            var disk = await DiskAsync(trustedRoot, path, token);

            var (ours, oursCrlf) = await SideAsync(trustedRoot, path, oursStage.Id, token);
            var (theirs, theirsCrlf) = await SideAsync(trustedRoot, path, theirsStage.Id, token);
            // Two new files with the same name have nothing in common, which Git merges as an empty file.
            var common = stages.TryGetValue(1, out var baseStage) ? (await SideAsync(trustedRoot, path, baseStage.Id, token)).Text : "";
            if (oursCrlf is { } a && theirsCrlf is { } b && a != b)
                throw new RefusedException($"Git writes the two sides of {path} with different line endings. {Instead}");
            var crlf = oursCrlf ?? theirsCrlf ?? false;
            var text = Decode(path, disk);
            if (crlf)
            {
                var kept = text.Replace("\r\n", "\n");
                if (ToCrlf(kept) != text)
                    throw new RefusedException($"{path} mixes line endings where Git writes only CRLF. {Instead}");
                text = kept;
            }

            var folder = Directory.CreateTempSubdirectory("repolark-merge-");
            try
            {
                var (parts, style, edited) = await PartsAsync(trustedRoot, folder.FullName, path, ours, common, theirs, text, size, token);
                return new ConflictText(path, state.Operation, parts, style)
                {
                    Stages = Fingerprint(stages), Disk = disk, WritesCrlf = crlf, Edited = edited,
                    NewLine = MergeText.Lines(ours).Concat(MergeText.Lines(theirs)).Select(MergeText.Ending).FirstOrDefault(end => end.Length > 0) ?? "\n"
                };
            }
            finally
            {
                // It can hold a repository, whose objects Git makes read-only.
                GitRemoteSync.Delete(folder.FullName);
            }
        }, token);

    public Task<SavedConflictText> SaveConflictAsync(Repository trustedRoot, ConflictText opened, string text, CancellationToken token) =>
        Task.Run(async () =>
        {
            const string open = "Nothing was saved. Cancel, then open it again.";
            var (state, stages, resolved) = await ConflictedAsync(trustedRoot, opened.Path, token);
            if (resolved || state.Operation != opened.Operation || Fingerprint(stages) != opened.Stages)
                throw new RefusedException($"The conflict in {opened.Path} is not the one you opened. {open}");
            // The rules for this file can have changed too.
            await MarkerSizeAsync(trustedRoot, opened.Path, token);
            foreach (var stage in new[] { 2, 3 })
                if ((await SideAsync(trustedRoot, opened.Path, stages[stage].Id, token)).Crlf is { } crlf && crlf != opened.WritesCrlf)
                    throw new RefusedException($"The line ending rules for {opened.Path} changed since you opened it. {open}");
            byte[] content;
            try
            {
                content = Strict.GetBytes(opened.WritesCrlf ? ToCrlf(text) : text);
            }
            catch (EncoderFallbackException)
            {
                throw new RefusedException("The text has a character that cannot be saved as UTF-8. Nothing was saved.");
            }
            await ReplaceAsync(trustedRoot, opened.Path, Hash(opened.Disk), content,
                () => new RefusedException($"{opened.Path} changed on disk since you opened it. {open}"), token);
            return new SavedConflictText(opened.Path, opened.Stages, opened.Disk, Hash(content));
        }, token);

    public Task UndoSaveConflictAsync(Repository trustedRoot, SavedConflictText saved, CancellationToken token) =>
        Task.Run(async () =>
        {
            var stages = await new GitReader(Executable).StagesAsync(Root(trustedRoot), token, "-u", saved.Path);
            if (Fingerprint(stages.GetValueOrDefault(saved.Path) ?? []) != saved.Stages)
                throw new UndoRefusedException($"{saved.Path} was resolved since it was saved. Nothing was changed.");
            await ReplaceAsync(trustedRoot, saved.Path, saved.After, saved.Before,
                () => new UndoRefusedException($"{saved.Path} changed since it was saved. Nothing was changed."), token);
        }, token);

    private static string Fingerprint(Dictionary<int, (string Mode, string Id)> stages) =>
        string.Join('\n', stages.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} {pair.Value.Mode} {pair.Value.Id}"));

    private static string ToCrlf(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private static string Decode(string path, byte[] content)
    {
        if (content.AsSpan().Contains((byte)0)) throw new RefusedException($"{path} is not a text file. {Instead}");
        try
        {
            return Strict.GetString(content);
        }
        catch (DecoderFallbackException)
        {
            throw new RefusedException($"{path} is not valid UTF-8, so saving it here could change it. {Instead}");
        }
    }

    // The file as it is, if it is one that can be replaced.
    private static async Task<byte[]> DiskAsync(Repository repository, string path, CancellationToken token)
    {
        var info = new FileInfo(Resolve(Root(repository), path));
        if (info.LinkTarget != null) throw new RefusedException($"{path} is a link on disk. Keep one side, or resolve it with Git.");
        if (!info.Exists) throw new RefusedException($"{path} is not on disk. Keep one side, or accept the deletion.");
        if (info.Length > GitReader.MarkerLimit) throw new RefusedException($"{path} is too large to resolve here. {Instead}");
        return await File.ReadAllBytesAsync(info.FullName, token);
    }

    // Refuses a file that Git rewrites on its way in or out, and says how long its conflict markers are.
    private async Task<int> MarkerSizeAsync(Repository repository, string path, CancellationToken token)
    {
        var fields = Encoding.UTF8.GetString(await OutputAsync(repository, token, "check-attr", "-z", "filter",
            "working-tree-encoding", "ident", "merge", "conflict-marker-size", "--", path)).Split('\0');
        var values = fields.Chunk(3).Where(field => field.Length == 3).ToDictionary(field => field[1], field => field[2]);
        bool Set(string name) => values.GetValueOrDefault(name) is not (null or "unspecified" or "unset");
        if (Set("filter")) throw new RefusedException($"{path} goes through a Git filter, so its lines here are not those Git keeps. {Instead}");
        if (Set("working-tree-encoding")) throw new RefusedException($"Git changes the encoding of {path} on disk. {Instead}");
        if (Set("ident")) throw new RefusedException($"Git fills in the $Id$ lines of {path}. {Instead}");
        if (values.GetValueOrDefault("merge") is not (null or "unspecified" or "set" or "text"))
            throw new RefusedException($"The repository's settings do not merge {path} as text. {Instead}");
        return int.TryParse(values.GetValueOrDefault("conflict-marker-size"), out var size) && size > 0 ? size : 7;
    }

    // One side as Git keeps it, and whether Git writes it to disk with CRLF. That is null when there is no line to tell by.
    private async Task<(string Text, bool? Crlf)> SideAsync(Repository repository, string path, string id, CancellationToken token)
    {
        if (!long.TryParse(await LineAsync(repository, token, "cat-file", "-s", id), out var size) || size > GitReader.MarkerLimit)
            throw new RefusedException($"{path} is too large to resolve here. {Instead}");
        var text = Decode(path, await OutputAsync(repository, token, "cat-file", "blob", id));
        var written = Decode(path, await OutputAsync(repository, token, "cat-file", "--filters", $"--path={path}", id));
        if (written == text) return (text, text.Contains('\n') ? false : null);
        return written == ToCrlf(text) ? (text, true)
            : throw new RefusedException($"Git changes {path} when it writes it to disk. {Instead}");
    }

    private async Task<(IReadOnlyList<MergePart> Parts, MarkerStyle Style, bool Edited)> PartsAsync(Repository repository,
        string folder, string path, string ours, string common, string theirs, string disk, int size, CancellationToken token)
    {
        async Task<string> Put(string name, string text)
        {
            var file = Path.Combine(folder, name);
            await File.WriteAllBytesAsync(file, Strict.GetBytes(text), token);
            return file;
        }
        string[] files = [await Put("ours", ours), await Put("base", common), await Put("theirs", theirs)];
        var (oursLines, commonLines, theirsLines, diskLines) =
            (MergeText.Lines(ours), MergeText.Lines(common), MergeText.Lines(theirs), MergeText.Lines(disk));
        var unused = MergeText.UnusedMarkerSize(oursLines, commonLines, theirsLines);

        // Text that Git cannot merge gives null.
        IReadOnlyList<MergePart>? Read(string? text) => text == null || MergeText.Parse(text, unused) is not { } found ? null
            : MergeText.Unended(found, oursLines, commonLines, theirsLines);

        Repository? apart = null;
        async Task<IReadOnlyList<MergePart>?> AsMerged(string style)
        {
            apart ??= await ApartAsync(repository, Path.Combine(folder, "merge"), [Strict.GetBytes(common), Strict.GetBytes(ours), Strict.GetBytes(theirs)],
                unused, token);
            var tree = await MergeAsync(apart, token, "-c", $"merge.conflictStyle={style}", "-c", "merge.renormalize=false",
                "merge-tree", "--write-tree", "ours", "theirs");
            return tree is not { Length: > 0 } ? null
                : Read(Strict.GetString(await OutputAsync(apart, token, "cat-file", "blob", $"{tree.Split('\n')[0]}:file")));
        }

        async Task<IReadOnlyList<MergePart>?> AsFiles(string style) => Read(await MergeAsync(repository, token,
            ["-c", $"merge.conflictStyle={style}", "merge-file", "--stdout", "--quiet", $"--marker-size={unused}", .. files]));

        var style = (await LineAsync(repository, token, "config", "--get", "merge.conflictStyle"))?.ToLowerInvariant();
        if (style is not ("diff3" or "zdiff3")) style = "merge";
        string Label(char mark, string otherwise) => diskLines.FirstOrDefault(line => MergeText.IsMarker(line, mark, size)) is not { } line
            ? otherwise : MergeText.Body(line)[size..].TrimStart(' ');
        var markers = new MarkerStyle(size, style != "merge", Label('<', "ours"), Label('|', "base"), Label('>', "theirs"));

        // Merging commits and merging files compare lines in two different ways, and Git uses the second to bring a conflict back.
        var merges = new List<(IReadOnlyList<MergePart> Parts, Func<string, Task<IReadOnlyList<MergePart>?>> Again)>();
        IReadOnlyList<MergePart>? parts = null;
        foreach (var way in new[] { AsMerged, AsFiles })
        {
            if (await way(style) is not { } merge) continue;
            merges.Add((merge, way));
            var written = new ResolutionDraft(new(path, GitOperation.None, merge, markers) { Stages = "", Disk = [] }).Text();
            if (!Plain(written, size).SequenceEqual(Plain(disk, size))) continue;
            if (!merge.Any(part => part.Conflict))
                throw new RefusedException($"No lines of {path} conflict. Check the file, then choose Mark resolved.");
            parts = style == "merge" && await way("diff3") is { } listed ? MergeText.WithBase(merge, listed) : merge;
            break;
        }
        if (merges.Count == 0) throw new RefusedException($"Git cannot merge the two sides of {path} as text. {Instead}");
        var edited = parts == null;
        if (parts == null)
        {
            // Text that looks like a marker would leave it open which lines are the conflict.
            var read = MergeText.HasMarker(oursLines.Concat(commonLines).Concat(theirsLines), size) ? null : MergeText.Parse(disk, size);
            if (read != null && !read.Any(part => part.Conflict))
                throw new RefusedException($"No conflict markers are left in {path}. Check the file, then choose Mark resolved.");
            foreach (var (merge, way) in merges)
            {
                if (read == null || MergeText.Match(read, merge, markers.WithBase) == null) continue;
                parts = MergeText.Match(read, style == "merge" && await way("diff3") is { } listed ? MergeText.WithBase(merge, listed) : merge,
                    withBase: false);
                break;
            }
            if (parts == null)
                throw new RefusedException($"{path} is not as Git left it, and its conflict markers do not match the two sides. "
                    + "It was not changed. Finish it with Open in editor, then choose Mark resolved.");
        }

        async Task<IReadOnlyList<LineEdit>> Edits(string file, bool side)
        {
            var taken = await Put(side ? "theirs-taken" : "ours-taken", string.Concat(MergeText.All(parts, side)));
            return await EditsAsync(repository, file, taken, token);
        }
        return (MergeText.Align(parts, oursLines, await Edits(files[0], false), theirsLines, await Edits(files[2], true)), markers, edited);
    }

    // Marker lines name their sides, which differ between commands, and so can their endings.
    private static IEnumerable<string> Plain(string text, int size) => MergeText.Lines(text).Select(line =>
        line.Length > 0 && "<|=>".Contains(line[0]) && MergeText.IsMarker(line, line[0], size) ? line[..size] : line);

    // A repository with nothing but the three texts, in which Git merges them exactly as it merges commits. Nothing is
    // written to the user's repository, and none of its settings, hooks or attributes apply.
    private async Task<Repository> ApartAsync(Repository repository, string folder, byte[][] stages, int size, CancellationToken token)
    {
        await RunAsync(repository, [], token, "init", "--quiet", "--template=", folder);
        var apart = new Repository(folder);
        Directory.CreateDirectory(Path.Combine(folder, ".git", "info"));
        await File.WriteAllTextAsync(Path.Combine(folder, ".git", "info", "attributes"),
            $"file merge -text -filter -ident -working-tree-encoding conflict-marker-size={size}\n", token);
        using var input = new MemoryStream();
        void Add(string text) => input.Write(Encoding.UTF8.GetBytes(text));
        foreach (var (i, name) in new[] { "base", "ours", "theirs" }.Index())
        {
            Add($"commit refs/heads/{name}\nmark :{i + 1}\ncommitter RepoLark <repolark@localhost> 0 +0000\ndata 0\n");
            if (i > 0) Add("from :1\n");
            Add($"M 100644 inline file\ndata {stages[i].Length}\n");
            input.Write(stages[i]);
            Add("\n");
        }
        await RunAsync(apart, input.ToArray(), token, "fast-import", "--quiet");
        return apart;
    }

    // What a merge prints. Null when Git cannot make it, or is too old to.
    private async Task<string?> MergeAsync(Repository repository, CancellationToken token, params string[] command)
    {
        using var output = new MemoryStream();
        try
        {
            await RunAsync(repository, [], token, output, command);
        }
        catch (GitException ex) when (ex.ExitCode is > 0 and < 128)
        {
            // The exit code says that there are conflicts.
        }
        catch (GitException)
        {
            return null;
        }
        return Strict.GetString(output.ToArray());
    }

    private async Task<IReadOnlyList<LineEdit>> EditsAsync(Repository repository, string before, string after, CancellationToken token)
    {
        using var output = new MemoryStream();
        try
        {
            await RunAsync(repository, [], token, output, ["-c", "core.autocrlf=false", "diff", "--no-index", "--no-ext-diff", "--no-textconv", "--no-color",
                "--text", "--unified=0", "--inter-hunk-context=0", "--", before, after]);
        }
        catch (GitException ex) when (ex.ExitCode == 1)
        {
            // They differ.
        }
        var edits = new List<LineEdit>();
        foreach (var line in Encoding.UTF8.GetString(output.ToArray()).Split('\n'))
        {
            // Lines of the files themselves start with a sign.
            if (!line.StartsWith("@@ -", StringComparison.Ordinal)) continue;
            static (int Start, int Count) Range(string field)
            {
                var numbers = field[1..].Split(',');
                var count = numbers.Length > 1 ? int.Parse(numbers[1]) : 1;
                // Without lines, it names the line before.
                return (int.Parse(numbers[0]) - (count > 0 ? 1 : 0), count);
            }
            var fields = line.Split(' ');
            var (old, current) = (Range(fields[1]), Range(fields[2]));
            edits.Add(new(old.Start, old.Count, current.Start, current.Count));
        }
        return edits;
    }

    // Writes beside the file and then puts that in its place, so the file is never half written.
    private static async Task ReplaceAsync(Repository repository, string path, string expected, byte[] content,
        Func<Exception> changed, CancellationToken token)
    {
        var full = Resolve(Root(repository), path);
        async Task<bool> Same()
        {
            var info = new FileInfo(full);
            return info.LinkTarget == null && info.Exists && Hash(await File.ReadAllBytesAsync(full, token)) == expected;
        }
        if (!await Same()) throw changed();
        var beside = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}.tmp");
        try
        {
            await using (var file = new FileStream(beside, FileMode.CreateNew, FileAccess.Write))
            {
                await file.WriteAsync(content, token);
                file.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(beside, File.GetUnixFileMode(full));
            // As late as it can be.
            if (Resolve(Root(repository), path) != full || !await Same()) throw changed();
            token.ThrowIfCancellationRequested();
            // On Windows this keeps who may use the file.
            if (OperatingSystem.IsWindows()) File.Replace(beside, full, null);
            else File.Move(beside, full, overwrite: true);
        }
        finally
        {
            File.Delete(beside);
        }
    }
}
