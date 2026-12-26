using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using RepoLark.Core;

namespace RepoLark.Desktop;

// The versions of a file that a text diff cannot show: images side by side, and what is known about a Git LFS file.
public partial class FileContentView : UserControl
{
    private readonly List<ImagePreview> _images = [];
    private Func<CancellationToken, Task<FileContents>>? _read;
    private ContentNames? _names;
    private CancellationToken _lifetime;
    // The latest read. Another one, or none, in its place means that what it brings is not wanted any more.
    private CancellationTokenSource? _reading;
    private bool _setting;

    public FileContentView()
    {
        InitializeComponent();
        Clear();
        Scroller.KeyDown += ScrollWithKeys;
    }

    // Reads and shows the versions. False when there is nothing to show, and null when something newer took its place.
    internal async Task<bool?> LoadAsync(ContentNames names, Func<CancellationToken, Task<FileContents>> read, CancellationToken lifetime)
    {
        Clear();
        (_names, _read, _lifetime) = (names, read, lifetime);
        return await ReadAsync(actual: false);
    }

    private async Task<bool?> ReadAsync(bool actual)
    {
        _reading?.Cancel();
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _reading = reading;
        Status.Text = "Reading the file…";
        Status.IsVisible = true;
        var images = new List<ImagePreview>();
        try
        {
            var contents = await _read!(reading.Token);
            if (_reading != reading) return null;
            if (!ContentText.IsWorthShowing(contents))
            {
                Clear();
                return false;
            }
            var looks = new List<PairLook>();
            foreach (var pair in contents.Pairs)
            {
                var decoded = await ImagePreview.DecodeAsync(pair.Old.Content, pair.New.Content, actual, reading.Token);
                images.AddRange(new[] { decoded.Old, decoded.New }.OfType<ImagePreview>());
                // It can have been closed while the last image was decoded.
                if (_reading != reading) return null;
                looks.Add(Look(pair, contents, decoded.Old, decoded.New, decoded.OldProblem, decoded.NewProblem, decoded.Same, actual));
            }
            Show(contents, looks, images, actual);
            images.Clear();
            return true;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            if (_reading != reading) return null;
            Release();
            LfsNote.IsVisible = Zoom.IsVisible = false;
            Status.Text = "Cannot read the versions of this file. Select it to try again.";
            return true;
        }
        finally
        {
            foreach (var image in images) image.Dispose();
            if (_reading == reading) _reading = null;
        }
    }

    private PairLook Look(VersionPair pair, FileContents contents, ImagePreview? old, ImagePreview? current, ImageProblem oldProblem,
        ImageProblem newProblem, bool? same, bool actual)
    {
        var (before, after) = _names!.Sides(pair.Part);
        var renamed = _names.File.OriginalPath is { } original && pair.Part != ComparedPart.NotStaged && pair.Old.State != ContentState.Absent ? original : null;
        SideLook Side(string title, string? path, FileVersion side, ImagePreview? image, ImageProblem problem, bool isNew) =>
            new(title, path, ContentText.Facts(side))
            {
                Lfs = ContentText.Lfs(side), Instead = image == null ? ContentText.Instead(side, problem, isNew, pair.Part) : null,
                Image = image?.Bitmap, Actual = actual
            };
        return new(contents.Pairs.Count > 1 ? ContentText.Part(pair.Part) : null,
            Side(before, renamed, pair.Old, old, oldProblem, false),
            Side(after, renamed == null ? null : _names.File.Path, pair.New, current, newProblem, true),
            ContentText.Change(pair, same));
    }

    private void Show(FileContents contents, IReadOnlyList<PairLook> looks, IReadOnlyList<ImagePreview> images, bool actual)
    {
        Release();
        _images.AddRange(images);
        Pairs.ItemsSource = looks;
        Status.IsVisible = false;
        var (advice, command) = contents.UsesLfs ? ContentText.Help(contents, _names!) : default;
        LfsAdvice.Text = advice;
        LfsCommand.Text = command;
        LfsNote.IsVisible = advice != null;
        LfsCommand.IsVisible = command != null;

        // An image that was already too large is not in the way of the others.
        var shown = contents.Pairs.SelectMany(pair => new[] { pair.Old, pair.New }).Select(ContentText.Header)
            .Where(header => header is { Drawn: true, HasSize: true, IsTooLarge: false }).ToArray();
        var fits = shown.All(header => header!.Width * header.Height <= ImagePreview.ActualPixelLimit);
        Zoom.IsVisible = images.Count > 0;
        // Tab gets stuck on a remembered choice that is not on screen.
        if (!Zoom.IsVisible) KeyboardNavigation.SetTabOnceActiveElement(Zoom, null);
        Actual.IsEnabled = fits;
        ToolTip.SetTip(Actual, fits ? null : $"Only images up to {ImagePreview.ActualPixelLimit / 1_000_000} megapixels can be shown at their actual size");
        _setting = true;
        Zoom.SelectedIndex = actual && fits ? 1 : 0;
        _setting = false;
    }

    internal bool IsReading => _reading != null;

    // Takes everything away and stops what is being read.
    internal void Clear()
    {
        _reading?.Cancel();
        _reading = null;
        _read = null;
        _names = null;
        Release();
        Status.IsVisible = LfsNote.IsVisible = Zoom.IsVisible = false;
        _setting = true;
        Zoom.SelectedIndex = 0;
        _setting = false;
        Scroller.Offset = default;
    }

    private void Release()
    {
        Pairs.ItemsSource = null;
        foreach (var image in _images) image.Dispose();
        _images.Clear();
    }

    // The versions are read again rather than kept, which would hold every file twice.
    private async void ZoomChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_setting || _read == null) return;
        if (await ReadAsync(actual: Zoom.SelectedIndex == 1) != false) return;
        Status.Text = "The file is not what it was. Select it again.";
        Status.IsVisible = true;
    }

    private static void ScrollWithKeys(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        // From the part that has the keyboard outwards, so that an image at its end moves the page.
        for (var part = e.Source as Control; part != null; part = part.Parent as Control)
        {
            if (e.Source is not ScrollViewer || part is not ScrollViewer scroller) continue;
            var before = scroller.Offset;
            switch (e.Key)
            {
                case Key.Up: scroller.LineUp(); break;
                case Key.Down: scroller.LineDown(); break;
                case Key.Left: scroller.LineLeft(); break;
                case Key.Right: scroller.LineRight(); break;
                default: return;
            }
            if (scroller.Offset == before) continue;
            e.Handled = true;
            return;
        }
    }
}
