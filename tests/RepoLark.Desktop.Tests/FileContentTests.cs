using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RepoLark.Core;
using RepoLark.Git;
using SkiaSharp;

namespace RepoLark.Desktop.Tests;

// Images and Git LFS files in the window, with Git itself, in a repository made for the test. The images are drawn here.
public sealed class FileContentTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repolark-content-ui-");

    public FileContentTests()
    {
        Git("init", "--quiet", "--initial-branch=main", "--template=");
        foreach (var (key, value) in new[] { ("user.name", "Fixture"), ("user.email", "test@example.invalid"),
                     ("commit.gpgSign", "false"), ("core.autocrlf", "false"), ("core.hooksPath", ".git/hooks") })
            Git("config", key, value);
        Write("README.md", "Orchard\n"u8.ToArray());
        Commit("Create Orchard workspace");
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _root.Delete(recursive: true);
    }

    private string At(string path) => Path.Combine(_root.FullName, path);

    private void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllBytes(At(path), content);
    }

    private void Commit(string message)
    {
        Git("add", "--all");
        Git("commit", "--quiet", "-m", message);
    }

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = At("empty.gitconfig");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.TrimEnd();
    }

    // A ring on nothing, so that what is behind it shows.
    internal static byte[] Draw(int width, int height, SKColor color, SKEncodedImageFormat format = SKEncodedImageFormat.Png, bool opaque = false)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(opaque ? SKColors.White : SKColors.Transparent);
            using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = width / 8f };
            canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 3f, paint);
        }
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    // The same pixels with a note in the file, which decoders skip.
    private static byte[] WithNote(byte[] png)
    {
        byte[] chunk = [.. "tEXt"u8, .. "Comment\0again"u8];
        var crc = uint.MaxValue;
        foreach (var value in chunk)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        crc = ~crc;
        return [.. png[..33], 0, 0, 0, (byte)(chunk.Length - 4), .. chunk, (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc, .. png[33..]];
    }

    private static byte[] Sized(byte[] png, uint width, uint height)
    {
        var changed = png.ToArray();
        foreach (var (at, value) in new[] { (16, width), (20, height) })
            for (var i = 0; i < 4; i++) changed[at + i] = (byte)(value >> 8 * (3 - i));
        return changed;
    }

    private static string Oid(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
    internal static byte[] Pointer(byte[] content) =>
        Encoding.UTF8.GetBytes($"version https://git-lfs.github.com/spec/v1\noid sha256:{Oid(content)}\nsize {content.Length}\n");
    private void Cache(byte[] content, byte[]? instead = null) =>
        Write($".git/lfs/objects/{Oid(content)[..2]}/{Oid(content)[2..4]}/{Oid(content)}", instead ?? content);

    private async Task<(MainWindow Window, WorkspaceView Workspace)> OpenAsync(ThemePreference theme = ThemePreference.Light)
    {
        var window = new MainWindow(new GitReader(GitReader.Discover()!), settings: new SettingsStore { State = new() { Theme = theme } }) { Width = 1200, Height = 860 };
        window.Show();
        await window.OpenAsync(new(_root.FullName));
        var workspace = window.ActiveView!.Workspace;
        await Until(() => !workspace.IsBusy);
        return (window, workspace);
    }

    private static async Task Until(Func<bool> done, string? what = null)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(done(), what);
    }

    private static async Task<DiffView> OpenChangeAsync(MainWindow window, WorkspaceView workspace, string path)
    {
        var view = workspace.LocalView;
        await Until(() => !workspace.IsBusy);
        view.Select(view.Model.Files.Single(entry => entry.File.Path == path));
        await Until(() => view.Open?.File.Path == path && view.WorkingDiff.HasContent && !workspace.IsBusy, $"{path} did not open");
        await SettleAsync(window, view.WorkingDiff);
        return view.WorkingDiff;
    }

    private static async Task SettleAsync(MainWindow window, DiffView diff)
    {
        await Until(() => !diff.Contents.IsReading, "still reading the versions");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static PairLook[] Pairs(DiffView diff)
    {
        Assert.True(diff.ShowsContent);
        return diff.Contents.Pairs.ItemsSource!.Cast<PairLook>().ToArray();
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task StagedAndWorkingImagesAreShownSideBySideInBothThemes(ThemePreference theme)
    {
        Write("icon.png", Draw(200, 200, SKColors.SeaGreen));
        Commit("Add an icon");
        Write("icon.png", Draw(320, 200, SKColors.RoyalBlue));
        Git("add", "icon.png");
        Write("icon.png", Draw(320, 200, SKColors.OrangeRed, SKEncodedImageFormat.Webp));
        Write("only.jpg", Draw(90, 60, SKColors.Purple, SKEncodedImageFormat.Jpeg, opaque: true));
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var diff = await OpenChangeAsync(window, workspace, "icon.png");
            var pairs = Pairs(diff);
            Assert.Equal(["Staged", "Not staged"], pairs.Select(pair => pair.Title));
            Assert.Equal(["Last commit", "Staged", "Staged", "On disk"], pairs.SelectMany(pair => new[] { pair.Old.Title, pair.New.Title }));
            Assert.StartsWith("PNG · 200 × 200 · ", pairs[0].Old.Facts);
            Assert.StartsWith("200 × 200 → 320 × 200 · ", pairs[0].Change);
            Assert.StartsWith("PNG → WebP · ", pairs[1].Change);
            Assert.All(pairs, pair => Assert.True(pair.Old.HasImage && pair.New.HasImage));
            Assert.Equal(4, ImagePreview.Live);
            // The words about lines go with the lines, and all of it comes back.
            Assert.False(diff.DiffLines.IsVisible || diff.WrapLines.IsVisible || diff.HunkNavigation.IsVisible);
            Assert.False(diff.Contents.LfsNote.IsVisible);
            var images = diff.Contents.GetVisualDescendants().OfType<Image>().Where(image => image.IsEffectivelyVisible).ToArray();
            Assert.Equal(4, images.Length);
            Assert.All(images, image => Assert.Contains(" × ", ControlAutomationPeer.CreatePeerForElement(image).GetName()));
            // The background shows through, in two shades of the theme.
            var board = diff.Contents.GetVisualDescendants().OfType<Checkerboard>().First();
            Assert.NotEqual(((ISolidColorBrush)board.First!).Color, ((ISolidColorBrush)board.Second!).Color);
            WindowTests.Capture(window, $"content-images-{theme}".ToLowerInvariant());

            Assert.Equal("Show text diff", diff.ContentToggle.Content);
            Press(diff.ContentToggle);
            Assert.True(diff.DiffLines.IsVisible && diff.WrapLines.IsVisible && !diff.Contents.IsVisible);
            Assert.Contains(diff.DiffLines.Items.Cast<DiffRow>(), row => row.Code.StartsWith("Binary files", StringComparison.Ordinal));
            Press(diff.ContentToggle);
            Assert.True(diff.ShowsContent);

            diff = await OpenChangeAsync(window, workspace, "only.jpg");
            var added = Assert.Single(Pairs(diff));
            Assert.Equal(("No file", "The file did not exist yet.", false), (added.Old.Facts, added.Old.Instead, added.Old.HasImage));
            Assert.StartsWith("JPEG · 90 × 60", added.New.Facts);
            Assert.Null(added.Change);
            Assert.Equal(1, ImagePreview.Live);
            WindowTests.Capture(window, $"content-added-{theme}".ToLowerInvariant());
        }
        finally
        {
            window.Close();
        }
        await Until(() => ImagePreview.Live == 0, "a closed window keeps its images");
    }

    [AvaloniaFact]
    public async Task HistoryComparisonAndStashShowTheirOwnVersions()
    {
        Write("a.png", Draw(40, 40, SKColors.Red));
        Commit("One");
        var first = Git("rev-parse", "HEAD")[..8];
        Write("a.png", Draw(50, 50, SKColors.Red));
        Commit("Two");
        Git("mv", "a.png", "b.png");
        Commit("Three");
        Write("b.png", Draw(60, 60, SKColors.Red));
        Git("stash", "push", "--quiet");
        var (window, workspace) = await OpenAsync();
        try
        {
            workspace.Nav.SelectedIndex = 1;
            var history = workspace.HistoryView;
            await Until(() => !workspace.IsBusy && workspace.LoadedCommits.Count == 4);
            async Task<PairLook> ShowAsync(string subject, string path)
            {
                history.History.SelectedItem = workspace.LoadedCommits.Single(row => row.Commit.Subject == subject);
                await Until(() => !workspace.IsBusy && (history.Details.DataContext as Commit)?.Subject == subject && history.Details.IsVisible);
                var files = await workspace.Reader!.CommitFilesAsync(workspace.Repository!, (Commit)history.Details.DataContext!,
                    TestContext.Current.CancellationToken, history.Details.BaseId);
                await workspace.LoadAsync(workspace.Repository!, file: files.Single(file => file.Path == path));
                await SettleAsync(window, history.Details.CommitDiff);
                return Assert.Single(Pairs(history.Details.CommitDiff));
            }

            var pair = await ShowAsync("Two", "a.png");
            Assert.StartsWith("40 × 40 → 50 × 50", pair.Change);
            Assert.Equal((true, true), (pair.Old.Title.StartsWith("Parent ", StringComparison.Ordinal), pair.New.Title.StartsWith("Commit ", StringComparison.Ordinal)));
            // When the lines have the keyboard, what takes their place gets it.
            Press(history.Details.CommitDiff.ContentToggle);
            window.UpdateLayout();
            history.Details.CommitDiff.DiffLines.ContainerFromIndex(0)!.Focus();
            Assert.True(history.Details.CommitDiff.DiffLines.IsKeyboardFocusWithin);
            Press(history.Details.CommitDiff.ContentToggle);
            Assert.True(history.Details.CommitDiff.Contents.Scroller.IsFocused);

            // A rename alone has lines of its own, and the image is the same.
            pair = await ShowAsync("Three", "b.png");
            Assert.Equal(("a.png", "b.png", "The content is the same."), (pair.Old.Path, pair.New.Path, pair.Change));

            Press(history.Back);
            history.History.SelectedItem = workspace.LoadedCommits.Single(row => row.Commit.Subject == "One");
            await Until(() => !workspace.IsBusy && (history.Details.DataContext as Commit)?.Subject == "One" && history.Details.IsVisible);
            Press(history.CompareFrom);
            Assert.Equal(0, ImagePreview.Live);
            pair = await ShowAsync("Two", "a.png");
            Assert.Equal($"From {first}", pair.Old.Title);
            Assert.StartsWith("To ", pair.New.Title);

            workspace.Nav.SelectedIndex = 3;
            Assert.Equal(0, ImagePreview.Live);
            var stashes = workspace.Stashes;
            stashes.StashList.SelectedIndex = 0;
            await Until(() => stashes.Details.IsVisible);
            stashes.Details.CommitFiles.SelectedIndex = 0;
            await Until(() => stashes.Details.CommitDiff.ShowsContent);
            await SettleAsync(window, stashes.Details.CommitDiff);
            pair = Assert.Single(Pairs(stashes.Details.CommitDiff));
            Assert.Equal(("Commit the stash was made on", "Stash"), (pair.Old.Title, pair.New.Title));
            Assert.StartsWith("50 × 50 → 60 × 60", pair.Change);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public async Task LfsFilesSayWhereTheirContentIs(ThemePreference theme)
    {
        var (before, after) = (Draw(120, 120, SKColors.SeaGreen), Draw(120, 120, SKColors.RoyalBlue));
        var (lost, broken) = (Draw(10, 10, SKColors.Red), Draw(12, 12, SKColors.Red));
        Write("logo.png", Pointer(before));
        Write("lost.png", Pointer(before));
        Write("broken.png", Pointer(before));
        Write("almost.txt", "version https://git-lfs.github.com/spec/v1\nnot a pointer\n"u8.ToArray());
        Commit("Add pointers");
        Cache(before);
        Cache(after);
        Cache(broken, [.. broken[..^1], 7]);
        Write("logo.png", Pointer(after));
        Write("lost.png", Pointer(lost));
        Write("broken.png", Pointer(broken));
        Write("almost.txt", "version https://git-lfs.github.com/spec/v1\nstill not one\n"u8.ToArray());
        Git("add", "--all");
        var (window, workspace) = await OpenAsync(theme);
        try
        {
            var diff = await OpenChangeAsync(window, workspace, "logo.png");
            var pair = Assert.Single(Pairs(diff));
            Assert.True(pair.Old.HasImage && pair.New.HasImage);
            Assert.Equal($"Stored with Git LFS · {Oid(after)[..8]}. The content is in the local Git LFS folder.", pair.New.Lfs);
            Assert.StartsWith("PNG · 120 × 120", pair.New.Facts);
            // The pointers can still be read, and staged by the hunk.
            Press(diff.ContentToggle);
            Assert.Contains(diff.DiffLines.Items.OfType<HunkRow>(), row => row.Staged);
            Assert.True(diff.HunkNavigation.IsVisible);

            diff = await OpenChangeAsync(window, workspace, "lost.png");
            pair = Assert.Single(Pairs(diff));
            Assert.False(pair.New.HasImage);
            Assert.Null(pair.New.Instead);
            Assert.EndsWith("The content is not on this computer.", pair.New.Lfs);
            Assert.Equal(ContentText.Bytes(lost.Length), pair.New.Facts);
            Assert.Contains("RepoLark downloads nothing by itself.", diff.Contents.LfsAdvice.Text);
            Assert.Equal("git lfs pull", diff.Contents.LfsCommand.Text);
            WindowTests.Capture(window, $"content-lfs-{theme}".ToLowerInvariant());

            diff = await OpenChangeAsync(window, workspace, "broken.png");
            pair = Assert.Single(Pairs(diff));
            Assert.False(pair.New.HasImage);
            Assert.Contains("does not match the pointer", pair.New.Lfs);
            Assert.Equal("git lfs fsck", diff.Contents.LfsCommand.Text);

            diff = await OpenChangeAsync(window, workspace, "almost.txt");
            Assert.False(diff.ShowsContent || diff.ContentToggle.IsVisible);
            Assert.True(diff.DiffLines.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnLfsFileCanBeReadWhenItsFilterIsMissing()
    {
        Write(".gitattributes", "*.png filter=lfs\n"u8.ToArray());
        var image = Draw(30, 30, SKColors.Red);
        Write("a.png", Pointer(Draw(20, 20, SKColors.Red)));
        Commit("Add a pointer");
        Git("config", "filter.lfs.required", "true");
        Git("config", "filter.lfs.process", "repolark-no-such-program");
        Write("a.png", image);
        var (window, workspace) = await OpenAsync();
        try
        {
            var diff = await OpenChangeAsync(window, workspace, "a.png");
            var pair = Assert.Single(Pairs(diff));
            Assert.EndsWith("The content is on disk.", pair.New.Lfs);
            Assert.True(pair.New.HasImage);
            Assert.False(workspace.LocalView.Problem.IsVisible);
            Press(diff.ContentToggle);
            Assert.True(diff.Notice.IsVisible);
            Assert.Contains("the filter set for it did not run", diff.Notice.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void EveryStateOfLfsHasItsOwnWordsAndHelp()
    {
        var pointer = new LfsPointer(new string('a', 64), 2048);
        FileVersion Side(LfsState state) => new(ContentState.Read) { Lfs = state, Pointer = pointer };
        var states = Enum.GetValues<LfsState>().Where(state => state != LfsState.None).ToArray();
        Assert.Equal(states.Length, states.Select(state => ContentText.Lfs(Side(state))).Distinct().Count());
        ContentNames names = new(new("a", ".M"), _ => ("Old", "New"));
        (string?, string?) Help(FileVersion side, bool installed, ContentNames? named = null) =>
            ContentText.Help(new([new(ComparedPart.NotStaged, FileVersion.Absent, side)]) { LfsInstalled = installed }, named ?? names);
        Assert.Equal((null, null), Help(Side(LfsState.OnDisk), true));
        Assert.StartsWith("Git LFS is not installed on this computer.", Help(Side(LfsState.OnDisk), false).Item1);
        Assert.StartsWith("Git LFS is not installed on this computer.", Help(Side(LfsState.NotCached), false).Item1);
        Assert.Equal("git lfs checkout", Help(Side(LfsState.Cached) with { PointerOnDisk = true }, true).Item2);
        Assert.Equal("git lfs pull", Help(Side(LfsState.NotCached) with { PointerOnDisk = true }, true).Item2);
        Assert.Equal("git lfs fetch <remote> 0123456789ab", Help(Side(LfsState.NotCached), true, names with { Commit = "0123456789abcdef" }).Item2);
        Assert.Null(Help(Side(LfsState.NotCached), true, names with { FromStash = true }).Item2);
        Assert.Contains("only the pointer", ContentText.Lfs(Side(LfsState.NotCached) with { PointerOnDisk = true }));
    }

    [AvaloniaFact]
    public async Task WhatCannotBeShownSaysWhy()
    {
        var png = Draw(64, 64, SKColors.Red);
        var files = new Dictionary<string, (byte[] Content, string Says)>
        {
            ["cut.png"] = (png[..(png.Length / 2)], "cut short"),
            ["huge.png"] = (Sized(png, 60_000, 60_000), "too many pixels"),
            ["zero.png"] = (Sized(png, 0, 64), "no valid width and height"),
            ["noise.png"] = ([.. png[..40], .. Enumerable.Range(0, 200).Select(i => (byte)(i * 31))], "damaged"),
            ["tiff.png"] = ([(byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0], "cannot show TIFF"),
            ["program.png"] = ([1, 2, 0, 3], "not an image"),
            ["empty.png"] = ([.. "<svg\0"u8], "not an image")
        };
        foreach (var name in files.Keys) Write(name, png);
        Write("name.txt", [0, 1]);
        Write("drawing.svg", "<svg xmlns='a'>\n<a/>\n</svg>\n"u8.ToArray());
        Commit("Add images");
        foreach (var (name, file) in files) Write(name, file.Content);
        Write("name.txt", png); // The name says nothing.
        Write("drawing.svg", "<svg xmlns='a'>\n<b/>\n</svg>\n"u8.ToArray());
        var (window, workspace) = await OpenAsync();
        try
        {
            foreach (var (name, file) in files)
            {
                var pair = Assert.Single(Pairs(await OpenChangeAsync(window, workspace, name)));
                Assert.True(pair.Old.HasImage, name);
                Assert.False(pair.New.HasImage, name);
                Assert.Contains(file.Says, pair.New.Instead);
                Assert.Equal(1, ImagePreview.Live);
                if (name == "huge.png") WindowTests.Capture(window, "content-too-large");
            }
            Assert.True(Assert.Single(Pairs(await OpenChangeAsync(window, workspace, "name.txt"))).New.HasImage);

            var diff = await OpenChangeAsync(window, workspace, "drawing.svg");
            Assert.False(diff.ShowsContent);
            Assert.NotEmpty(diff.DiffLines.Items.OfType<HunkRow>());
            Assert.Contains("does not draw SVG images", diff.RemarkText.Text);
            Assert.True(diff.RemarkText.IsVisible);
            WindowTests.Capture(window, "content-svg");
            diff = await OpenChangeAsync(window, workspace, "name.txt");
            Assert.False(diff.RemarkText.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EveryFormatIsDecodedAndPixelsAreCompared()
    {
        var token = TestContext.Current.CancellationToken;
        var png = Draw(16, 16, SKColors.Red);
        // One red pixel.
        byte[] gif = [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 255, 0, 0, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0, 0x3B];
        byte[] bmp = [.. "BM"u8, 58, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 24, 0, .. new byte[24], 0, 0, 255, 0];
        byte[] icon = [0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, (byte)png.Length, (byte)(png.Length >> 8), 0, 0, 22, 0, 0, 0, .. png];
        foreach (var data in new[] { png, gif, bmp, icon, Draw(16, 16, SKColors.Red, SKEncodedImageFormat.Webp), Draw(16, 16, SKColors.Red, SKEncodedImageFormat.Jpeg, true) })
        {
            var (old, current, problem, _, same) = await ImagePreview.DecodeAsync(null, data, false, token);
            using (current)
            {
                Assert.True(current != null, $"{ImageHeader.Read(data)} {problem}");
                Assert.Equal((ImageHeader.Read(data)!.Width, ImageHeader.Read(data)!.Height), (current.Bitmap.PixelSize.Width, current.Bitmap.PixelSize.Height));
            }
            Assert.Null(old);
            Assert.Null(same);
        }

        async Task<bool?> Same(byte[] a, byte[] b)
        {
            var result = await ImagePreview.DecodeAsync(a, b, false, token);
            result.Old?.Dispose();
            result.New?.Dispose();
            return result.Same;
        }
        Assert.True(await Same(png, WithNote(png)));
        Assert.True(await Same(gif, bmp));
        Assert.False(await Same(png, Draw(16, 16, SKColors.Blue)));
        Assert.Null(await Same(png, Draw(17, 16, SKColors.Red)));
        Assert.Null(await Same(png, png[..60]));

        // Larger than there is room for: made smaller, unless the user wants all of it.
        foreach (var format in new[] { SKEncodedImageFormat.Png, SKEncodedImageFormat.Jpeg })
        {
            var large = Draw(3000, 1500, SKColors.Red, format, opaque: true);
            var (_, fit, _, _, _) = await ImagePreview.DecodeAsync(null, large, false, token);
            Assert.Equal(new PixelSize(ImagePreview.FitSide, ImagePreview.FitSide / 2), fit!.Bitmap.PixelSize);
            fit.Dispose();
            var (_, whole, _, _, _) = await ImagePreview.DecodeAsync(null, large, true, token);
            Assert.Equal(new PixelSize(3000, 1500), whole!.Bitmap.PixelSize);
            whole.Dispose();
        }
        Assert.Equal(0, ImagePreview.Live);
    }

    [AvaloniaFact]
    public async Task ActualSizeScrollsWithTheKeyboardAndSidesStackWhenNarrow()
    {
        Write("a.png", Draw(1800, 1200, SKColors.SeaGreen));
        Write("b.png", Draw(64, 64, SKColors.Red));
        Commit("Add images");
        Write("a.png", WithNote(Draw(1800, 1200, SKColors.SeaGreen)));
        Write("b.png", Draw(4000, 3000, SKColors.Red));
        var (window, workspace) = await OpenAsync();
        try
        {
            var diff = await OpenChangeAsync(window, workspace, "a.png");
            var contents = diff.Contents;
            Assert.StartsWith("Same pixels, different file", Assert.Single(Pairs(diff)).Change);
            SidesPanel Sides() => contents.GetVisualDescendants().OfType<SidesPanel>().First();
            Assert.False(Sides().IsStacked);
            WindowTests.Capture(window, "content-fit");
            // The second choice, with the keyboard.
            contents.Fit.Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            await SettleAsync(window, diff);
            Assert.Equal(1, contents.Zoom.SelectedIndex);
            Assert.Equal(2, ImagePreview.Live);
            var picture = contents.GetVisualDescendants().OfType<ScrollViewer>().First(part => part.Classes.Contains("picture"));
            Assert.True(picture.Focusable);
            Assert.EndsWith("scrolls", AutomationProperties.GetName(picture));
            Assert.Equal(1800, picture.Extent.Width);
            picture.Focus(NavigationMethod.Tab);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.True(picture.Offset is { X: > 0, Y: > 0 });
            WindowTests.Capture(window, "content-actual");

            window.Width = window.MinWidth;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(Sides().IsStacked, $"{Sides().Bounds}");
            WindowTests.Capture(window, "content-narrow");

            // Back to where a new file starts, and this one is too large to show whole.
            diff = await OpenChangeAsync(window, workspace, "b.png");
            Assert.Equal(0, contents.Zoom.SelectedIndex);
            Assert.False(contents.Actual.IsEnabled);
            Assert.Contains("10 megapixels", (string)ToolTip.GetTip(contents.Actual)!);
            Assert.True(Assert.Single(Pairs(diff)).New.HasImage);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TabGoesOnFromAFileWithoutAnImage()
    {
        Write("a.png", Draw(20, 20, SKColors.Red));
        Write("model.bin", Pointer([1]));
        Write("notes.txt", "text\n"u8.ToArray());
        var (window, workspace) = await OpenAsync();
        try
        {
            var diff = await OpenChangeAsync(window, workspace, "a.png");
            diff.Contents.Fit.Focus(NavigationMethod.Tab);
            diff = await OpenChangeAsync(window, workspace, "model.bin");
            Assert.False(diff.Contents.Zoom.IsVisible);
            Assert.True(diff.Contents.LfsCommand.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.False(diff.IsKeyboardFocusWithin, "Tab stays in the file");

            // Nor does it stop where the choice is hidden with the images.
            diff = await OpenChangeAsync(window, workspace, "a.png");
            diff.Contents.Fit.Focus(NavigationMethod.Tab);
            Press(diff.ContentToggle);
            LeavesFromTheLines("the text of an image");
            Press(diff.ContentToggle);
            diff.Contents.Fit.Focus(NavigationMethod.Tab);
            diff = await OpenChangeAsync(window, workspace, "notes.txt");
            LeavesFromTheLines("a text file");

            void LeavesFromTheLines(string where)
            {
                window.UpdateLayout();
                diff.ContentToggle.IsVisible = false;
                diff.DiffLines.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
                for (var i = 0; i < 6 && diff.IsKeyboardFocusWithin; i++)
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Assert.False(diff.IsKeyboardFocusWithin, $"Tab stays in {where}");
                diff.ContentToggle.IsVisible = true;
                workspace.Refresh.Focus(NavigationMethod.Tab);
                for (var i = 0; i < 12 && !diff.IsKeyboardFocusWithin; i++)
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Assert.True(diff.IsKeyboardFocusWithin, $"Tab does not reach {where}");
            }
        }
        finally
        {
            window.Close();
        }
    }

    // Answers when the test says so.
    private sealed class SlowReader : IFileContentReader
    {
        public List<(string Path, TaskCompletionSource<FileContents> Answer, CancellationToken Token)> Asked { get; } = [];

        public Task<FileContents> WorkingContentsAsync(Repository root, FileChange file, CancellationToken token)
        {
            Asked.Add((file.Path, new(), token));
            return Asked[^1].Answer.Task;
        }

        public Task<FileContents> CommitContentsAsync(Repository root, Commit commit, FileChange file, CancellationToken token, string? baseId = null) => throw new NotSupportedException();
        public Task<FileContents> StashContentsAsync(Repository root, StashEntry stash, FileChange file, CancellationToken token) => throw new NotSupportedException();
        public static FileContents With(byte[] image) =>
            new([new(ComparedPart.NotStaged, FileVersion.Absent, new(ContentState.Read) { Content = image, Size = image.Length })]);
    }

    [AvaloniaFact]
    public async Task ALateAnswerNeverReplacesANewerOne()
    {
        Write("a.png", Draw(8, 8, SKColors.Red));
        Write("b.png", Draw(9, 9, SKColors.Red));
        Write("c.txt", "text\n"u8.ToArray());
        var (window, workspace) = await OpenAsync();
        try
        {
            var reader = new SlowReader();
            workspace.ContentReader = reader;
            var view = workspace.LocalView;
            async Task SelectAsync(string path)
            {
                view.Select(view.Model.Files.Single(entry => entry.File.Path == path));
                await Until(() => view.Open?.File.Path == path && !workspace.IsBusy && view.WorkingDiff.HasContent);
            }
            await SelectAsync("a.png");
            Assert.True(view.WorkingDiff.ShowsContent);
            Assert.Equal("Reading the file…", view.WorkingDiff.Contents.Status.Text);
            await SelectAsync("b.png");
            Assert.Equal(["a.png", "b.png"], reader.Asked.Select(asked => asked.Path));
            Assert.True(reader.Asked[0].Token.IsCancellationRequested);
            reader.Asked[1].Answer.SetResult(SlowReader.With(Draw(9, 9, SKColors.Red)));
            await SettleAsync(window, view.WorkingDiff);
            reader.Asked[0].Answer.SetResult(SlowReader.With(Draw(8, 8, SKColors.Red)));
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.StartsWith("PNG · 9 × 9", Assert.Single(Pairs(view.WorkingDiff)).New.Facts);

            // Nor does it come back over a text file.
            await SelectAsync("a.png");
            await SelectAsync("c.txt");
            reader.Asked[2].Answer.SetResult(SlowReader.With(Draw(8, 8, SKColors.Red)));
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.False(view.WorkingDiff.ShowsContent || view.WorkingDiff.ContentToggle.IsVisible);
            Assert.True(view.WorkingDiff.DiffLines.IsVisible);
            Assert.Equal(0, ImagePreview.Live);

            // What cannot be read says so where the image would be.
            await SelectAsync("a.png");
            reader.Asked[3].Answer.SetException(new IOException("/secret/place"));
            await SettleAsync(window, view.WorkingDiff);
            Assert.Equal("Cannot read the versions of this file. Select it to try again.", view.WorkingDiff.Contents.Status.Text);

            // Closing the tab stops a read as well.
            await SelectAsync("b.png");
            workspace.Close();
            Assert.True(reader.Asked[4].Token.IsCancellationRequested);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GoingBackAndForthHoldsNoMoreThanOneFile()
    {
        for (var i = 0; i < 4; i++) Write($"{i}.png", Draw(300 + i, 300, SKColors.Red));
        Commit("Add images");
        for (var i = 0; i < 4; i++) Write($"{i}.png", Draw(300 + i, 300, SKColors.Blue));
        var (window, workspace) = await OpenAsync();
        try
        {
            for (var i = 0; i < 40; i++)
            {
                await OpenStillAsync($"{i % 4}.png", _ => Assert.Equal(2, ImagePreview.Live));
                // The file changes on disk while it is on screen.
                if (i % 10 != 9) continue;
                Write($"{i % 4}.png", Draw(500, 300, SKColors.Green));
                await workspace.LoadAsync(workspace.Repository!);
                await OpenStillAsync($"{i % 4}.png", diff =>
                {
                    Assert.StartsWith("PNG · 500 × 300", Assert.Single(Pairs(diff)).New.Facts);
                    Assert.Equal(2, ImagePreview.Live);
                });
            }

            // The watcher can notice the change later, and closes the file for it, so it is checked as soon as it shows.
            async Task OpenStillAsync(string path, Action<DiffView> check)
            {
                var diff = await OpenChangeAsync(window, workspace, path);
                for (var tries = 0; tries < 20 && !diff.ShowsContent; tries++)
                {
                    await Task.Delay(50, TestContext.Current.CancellationToken);
                    diff = await OpenChangeAsync(window, workspace, path);
                }
                Assert.True(diff.ShowsContent);
                check(diff);
            }
            workspace.Close();
            Assert.Equal(0, ImagePreview.Live);
        }
        finally
        {
            window.Close();
        }
    }
}
