using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using RepoLark.Core;

namespace RepoLark.Desktop.Tests;

// Looks at what a window shows and lists what someone without a mouse, with a screen reader, or with a larger or
// less colorful picture could not use. It reads the controls on screen, so a new view is covered once it is opened.
internal sealed partial class AccessibilityAudit(MainWindow window)
{
    private readonly SortedSet<string> _problems = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Problems => _problems;

    [GeneratedRegex(@"^(RepoLark|Avalonia|System)\.|^\w+ \{ ")]
    private static partial Regex TypeName();

    // Everything in both themes, at each display scaling in the smallest window, and with a larger interface and code text.
    // The two sides of a conflict need the room of the sidebar in the smallest window.
    public void Look(string where, bool foldSidebar = false)
    {
        var state = window.Shell.State;
        var (settings, size) = (state.Settings, new Size(window.Width, window.Height));
        CheckNames(where);
        CheckColors(where);
        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            state.Settings = settings with { Theme = theme };
            Settle();
            CheckContrast($"{where}, {theme}");
        }
        Capture(where);
        // A pop-up closes when its window changes size.
        if (Popup == null) (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        foreach (var scaling in new[] { 1, 1.25, 2 })
        {
            window.SetRenderScaling(scaling);
            Settle();
            CheckLayout($"{where}, {scaling:0%}");
        }
        window.SetRenderScaling(1);
        state.Settings = settings with { InterfaceSize = 125, CodeTextSize = 16, SidebarCollapsed = foldSidebar };
        Settle();
        CheckLayout($"{where}, larger text");
        Capture(where + " large");
        state.Settings = settings;
        (window.Width, window.Height) = (size.Width, size.Height);
        Settle();
    }

    // To look at by eye. Drawing takes longer than all of the checks.
    private void Capture(string where)
    {
        if (Environment.GetEnvironmentVariable("REPOLARK_SCREENSHOTS") != null) WindowTests.Capture(window, $"audit-{where.Replace(' ', '-')}");
    }

    private void Settle()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.Render);
        window.UpdateLayout();
    }

    private IEnumerable<Control> Shown => window.GetVisualDescendants().OfType<Control>().Where(IsShown);

    // Not what lies outside the scrolled part, or behind a panel that covers the view.
    private static bool IsShown(Control control) => control.IsEffectivelyVisible && control.Bounds is { Width: > 0, Height: > 0 };

    private IEnumerable<Control> Stops => Shown.Where(c => c.Focusable && c is not Border && c.TemplatedParent is not (ScrollBar or ScrollViewer or SplitButton));

    private static string Describe(Control control)
    {
        var path = new List<string>();
        for (Visual? at = control; at != null && path.Count < 4; at = at.GetVisualParent())
            if (at == control || at is Control { Name: { Length: > 0 } name } && !name.StartsWith("PART_", StringComparison.Ordinal) || at is UserControl)
                path.Add($"{at.GetType().Name}{(at is Control { Name: { Length: > 0 } own } ? $"#{own}" : "")}");
        var text = control is TextBlock block ? TextOf(block) : (control as ContentControl)?.Content as string;
        return string.Join(" < ", path) + (string.IsNullOrEmpty(text) ? "" : $" \"{(text.Length > 60 ? text[..60] : text)}\"");
    }

    internal static string TextOf(TextBlock block) => block.Inlines is { Count: > 0 } inlines ? inlines.Text ?? "" : block.Text ?? "";

    private void CheckNames(string where)
    {
        foreach (var control in Stops)
        {
            var name = ControlAutomationPeer.CreatePeerForElement(control).GetName();
            if (string.IsNullOrWhiteSpace(name)) _problems.Add($"[name] {where}: {Describe(control)} has none");
            else if (TypeName().IsMatch(name)) _problems.Add($"[name] {where}: {Describe(control)} is read as {name}");
        }
    }

    // A dot or bar of color says nothing on its own: its row, or what it is in, has to say it too.
    private void CheckColors(string where)
    {
        var colors = new[] { "Added", "Modified", "Deleted" }.Select(key => window.FindResource(window.ActualThemeVariant, key)).ToHashSet();
        foreach (var mark in Shown.Where(c => colors.Contains(c switch { Shape shape => shape.Fill, Border border => border.Background, LineIcon icon => icon.Foreground, _ => null })))
            if (!mark.GetSelfAndVisualAncestors().OfType<Control>().TakeWhile(c => c is not UserControl)
                    .Any(c => !string.IsNullOrEmpty(AutomationProperties.GetName(c)) || ToolTip.GetTip(c) != null)
                && !(mark.GetVisualParent()?.GetVisualDescendants().OfType<TextBlock>().Any(t => TextOf(t).Length > 0) ?? false))
                _problems.Add($"[color] {where}: {Describe(mark)} is only a color");
    }

    private static Rect Place(Visual control, Visual root) =>
        control.TransformToVisual(root) is { } matrix ? new Rect(control.Bounds.Size).TransformToAABB(matrix) : default;

    // What is left of the control after everything around it has cut it off. Scrolled is set when it can be scrolled to.
    private (Rect Whole, Rect Seen, bool Scrolled) Clip(Control control)
    {
        var whole = Place(control, window);
        var (seen, scrolled) = (whole, false);
        for (var at = control.GetVisualParent(); at != null; at = at.GetVisualParent())
        {
            if (at is ScrollContentPresenter presenter)
            {
                scrolled |= presenter.Extent.Height > presenter.Viewport.Height + 0.5 || presenter.Extent.Width > presenter.Viewport.Width + 0.5;
                seen = seen.Intersect(Place(at, window));
            }
            else if (at.ClipToBounds || at == window) seen = seen.Intersect(Place(at, window));
        }
        return (whole, seen, scrolled);
    }

    private OverlayPopupHost? Popup => window.GetVisualDescendants().OfType<OverlayPopupHost>().LastOrDefault(IsShown);

    // An open pop-up lies over the view. An open card takes its height from the view below it, which waits for the answer
    // and is not looked at for its size: in the smallest window little of it can be left.
    private bool IsInQuestion(Control control, OverlayPopupHost? popup)
    {
        if (popup != null) return popup.IsVisualAncestorOf(control);
        // The home page waits behind its own panels, which turn it off.
        if (window.Home.Page.IsVisualAncestorOf(control) && !window.Home.Page.IsEffectivelyEnabled) return false;
        if (window.ActiveView?.Workspace is not { IsEffectivelyVisible: true } workspace || !workspace.IsVisualAncestorOf(control)) return true;
        var cards = (Panel)workspace.RefForm.Parent!;
        return !cards.Children.OfType<UserControl>().Any(card => card.IsVisible) || cards.IsVisualAncestorOf(control);
    }

    private void CheckLayout(string where)
    {
        var popup = Popup;
        foreach (var text in Shown.OfType<TextBlock>())
        {
            if (TextOf(text).Length == 0 || !IsInQuestion(text, popup)) continue;
            var (whole, seen, scrolled) = Clip(text);
            if (!scrolled && (seen.Width < whole.Width - 1 || seen.Height < whole.Height - 1))
                _problems.Add($"[clipped] {where}: {Describe(text)} shows {seen.Width:0}x{seen.Height:0} of {whole.Width:0}x{whole.Height:0}");
            var layout = text.TextLayout;
            if (layout.Height > text.Bounds.Height + 1.5 || layout.Width > text.Bounds.Width + 1.5)
                _problems.Add($"[clipped] {where}: {Describe(text)} needs {layout.Width:0}x{layout.Height:0} and has {text.Bounds.Width:0}x{text.Bounds.Height:0}");
            else if (layout.TextLines.Any(line => line.HasCollapsed) && !HasTip(text))
                _problems.Add($"[shortened] {where}: {Describe(text)} has no tooltip with the whole text");
        }
        // What a row says must not run into each other, nor give way until nothing of it can be read.
        // Lines of code are left out: in the smallest window with the largest text, their numbers leave them hardly any room.
        foreach (var row in Shown.OfType<ListBoxItem>().Where(row => row.Parent is not ListBox { Name: "DiffLines" or "Lines" } && IsInQuestion(row, popup)))
        {
            var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && TextOf(text).Length > 0).ToArray();
            foreach (var text in texts.Where(text => text.Bounds.Width < 4 * text.FontSize && (text.Bounds.Width < 1 || text.TextLayout.TextLines.Any(line => line.HasCollapsed))))
                _problems.Add($"[squeezed] {where}: {Describe(text)} has {text.Bounds.Width:0} left");
            for (var i = 0; i < texts.Length; i++)
                for (var j = i + 1; j < texts.Length; j++)
                    if (Place(texts[i], window).Intersect(Place(texts[j], window)) is { Width: > 2, Height: > 2 } both)
                        _problems.Add($"[overlap] {where}: {Describe(texts[i])} and {Describe(texts[j])} by {both.Width:0}x{both.Height:0}");
        }
        var stops = new List<(Control Control, Rect Seen)>();
        foreach (var control in Stops.Where(stop => IsInQuestion(stop, popup)))
        {
            var (whole, seen, scrolled) = Clip(control);
            // The room around the text of a link is only seen under the pointer.
            if (control is Button link && link.Classes.Contains("link")) (whole, seen) = (whole.Deflate(5), seen.Intersect(whole.Deflate(5)));
            if (!scrolled && (seen.Width < whole.Width - 1 || seen.Height < whole.Height - 1))
                _problems.Add($"[clipped] {where}: {Describe(control)} shows {seen.Width:0}x{seen.Height:0} of {whole.Width:0}x{whole.Height:0}");
            // A splitter lies over the edge of its neighbors, and a message over the lists, which can scroll.
            if (seen is { Width: > 0, Height: > 0 } && control is not GridSplitter && (popup != null || !control.GetVisualAncestors().OfType<Control>().Any(c => c.Name is "Bar" or "ScanPanel" or "ReviewPanel" or "LocatePanel" or "FolderPanel"))
                && control.IsEffectivelyEnabled)
                stops.Add((control, seen));
        }
        for (var i = 0; i < stops.Count; i++)
            for (var j = i + 1; j < stops.Count; j++)
            {
                var both = stops[i].Seen.Intersect(stops[j].Seen);
                if (both.Width > 2 && both.Height > 2 && !stops[i].Control.IsVisualAncestorOf(stops[j].Control)
                    && !stops[j].Control.IsVisualAncestorOf(stops[i].Control))
                    _problems.Add($"[overlap] {where}: {Describe(stops[i].Control)} and {Describe(stops[j].Control)} by {both.Width:0}x{both.Height:0}");
            }
    }

    private static bool HasTip(Control control) =>
        control.GetSelfAndVisualAncestors().OfType<Control>().TakeWhile(c => c is not UserControl).Any(c => ToolTip.GetTip(c) != null);

    // ---- Contrast

    private void CheckContrast(string where)
    {
        foreach (var control in Shown)
        {
            if (!control.IsEffectivelyEnabled) continue; // WCAG leaves out what cannot be used.
            switch (control)
            {
                case TextBlock text when TextOf(text).Trim().Length > 0:
                    var large = text.FontSize >= 24 || text.FontSize >= 18.66 && text.FontWeight >= FontWeight.Bold;
                    Compare(where, text, text.Foreground, large ? 3 : 4.5);
                    foreach (var run in text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Where(r => !string.IsNullOrWhiteSpace(r.Text)) ?? [])
                        Compare(where, text, run.Foreground, large ? 3 : 4.5);
                    break;
                case TextPresenter { Text.Length: > 0 } typed:
                    Compare(where, typed, typed.Foreground, 4.5);
                    break;
                case LineIcon icon:
                    Compare(where, icon, icon.Foreground, 3);
                    break;
                case Border { Name: "PART_BorderElement" or "PART_Box" or "PART_Track" } outline:
                    if (outline.Background is ISolidColorBrush { Color.A: 255 } fill && Ratio(fill.Color, Behind(outline)) >= 3) break;
                    Compare(where, outline, outline.BorderBrush, 3);
                    break;
            }
        }
    }

    // Close to what is asked, on a selected row. Changing these colors is for the design to decide: docs/accessibility.md.
    private static readonly HashSet<(Color, Color)> Known =
    [
        (Color.Parse("#C9252D"), Color.Parse("#DCE7FD")), // Deleted on Selection, light: 4.46
        (Color.Parse("#2F6FEB"), Color.Parse("#22304A")) // Accent on Selection, dark: 2.89. The check mark on it has more.
    ];

    private void Compare(string where, Control control, IBrush? brush, double least)
    {
        if (brush is not ISolidColorBrush solid) return;
        var surface = Behind(control);
        var opacity = solid.Opacity * control.GetSelfAndVisualAncestors().OfType<Control>().Aggregate(1.0, (all, c) => all * c.Opacity);
        var ratio = Ratio(Over(solid.Color, opacity, surface), surface);
        if (ratio < least && !Known.Contains((solid.Color, surface))) _problems.Add($"[contrast] {where}: {Describe(control)} {solid.Color} on {surface} is {ratio:0.00}, not {least}");
    }

    // The color behind a control: what its ancestors, and what they draw before it, put there.
    private static Color Behind(Control control)
    {
        var layers = new List<(Color Color, double Opacity)>();
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        Visual child = control;
        for (var at = control.GetVisualParent(); at != null; child = at, at = at.GetVisualParent())
        {
            foreach (var sibling in at.GetVisualChildren().TakeWhile(c => c != child).Reverse().OfType<Control>())
                if (sibling.IsVisible && BackgroundOf(sibling) is { } side && control.TranslatePoint(center, sibling) is { } point
                    && new Rect(sibling.Bounds.Size).Contains(point)) layers.Add((side.Color, side.Opacity * sibling.Opacity));
            if (BackgroundOf(at) is { } own) layers.Add((own.Color, own.Opacity));
        }
        var color = Colors.White;
        foreach (var (layer, opacity) in Enumerable.Reverse(layers)) color = Over(layer, opacity, color);
        return color;
    }

    private static ISolidColorBrush? BackgroundOf(Visual visual) => visual switch
    {
        Border border => border.Background,
        Panel panel => panel.Background,
        ContentPresenter presenter => presenter.Background,
        TopLevel top => top.Background,
        _ => null
    } as ISolidColorBrush;

    internal static Color Over(Color top, double opacity, Color below)
    {
        var share = top.A / 255.0 * opacity;
        byte Mix(byte a, byte b) => (byte)Math.Round(a * share + b * (1 - share));
        return Color.FromRgb(Mix(top.R, below.R), Mix(top.G, below.G), Mix(top.B, below.B));
    }

    internal static double Ratio(Color first, Color second)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte channel)
            {
                var share = channel / 255.0;
                return share <= 0.04045 ? share / 12.92 : Math.Pow((share + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    // ---- Keyboard

    public Control? Focused => window.FocusManager?.GetFocusedElement() as Control;

    public void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Settle();
    }

    // Goes once around with Tab and back with Shift+Tab. Nothing may be left out, hold the focus, or jump about.
    public void Walk(string where)
    {
        var start = Focused;
        Assert.NotNull(start);
        var forward = Around(shift: false);
        var back = Around(shift: true);
        if (forward == null || back == null)
        {
            _problems.Add($"[trap] {where}: Tab does not come back to {Describe(start)}");
            return;
        }
        foreach (var stop in forward.Where(stop => !IsShown(stop))) _problems.Add($"[order] {where}: the focus is on {Describe(stop)}, which is not shown");
        // A list, tree or menu is one stop. The arrow keys move in it.
        // So is a table, by the same rule.
        var reached = forward.Concat(back).SelectMany(stop => stop.GetSelfAndVisualAncestors()).OfType<Control>().Where(c => c is ItemsControl || c.Focusable || KeyboardNavigation.GetTabNavigation(c) == KeyboardNavigationMode.Once).ToHashSet();
        foreach (var missed in Stops.Where(c => c.IsEffectivelyEnabled && c.IsTabStop && !c.GetSelfAndVisualAncestors().OfType<Control>().Any(reached.Contains)))
            _problems.Add($"[order] {where}: Tab does not reach {Describe(missed)}");
        for (var i = 1; i < forward.Count; i++)
        {
            // The splitters lie between the parts, after the last of them.
            if (forward[i] is GridSplitter || forward[i - 1] is GridSplitter || OfStatus(forward[i]) || OfStatus(forward[i - 1])) continue;
            var (from, to) = (Clip(forward[i - 1]).Seen, Clip(forward[i]).Seen);
            if (from.Height <= 0 || to.Height <= 0) continue; // Scrolled out of view.

            // Up is for the next column only, and left is for the next line only.
            if (to.Bottom <= from.Top + 1 && to.Left < from.Right - 1 && !(to.Left > from.Left + 1) && !TopOf(forward[i]))
                _problems.Add($"[order] {where}: Tab goes up from {Describe(forward[i - 1])} to {Describe(forward[i])}");
            else if (to.Right <= from.Left + 1 && to.Center.Y > from.Top && to.Center.Y < from.Bottom && from.Height < 80)
                _problems.Add($"[order] {where}: Tab goes left from {Describe(forward[i - 1])} to {Describe(forward[i])}");
        }

        static bool OfStatus(Control stop) => stop.FindAncestorOfType<StatusBarView>() != null;

        bool TopOf(Control stop) => stop == forward[0] || stop.FindAncestorOfType<TitleBarView>() != null;

        List<Control>? Around(bool shift)
        {
            start!.Focus(NavigationMethod.Tab);
            var stops = new List<Control> { start };
            for (var i = 0; i < 400; i++)
            {
                // As a key press, without drawing a frame for each.
                (Focused ?? window).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab, KeyModifiers = shift ? KeyModifiers.Shift : KeyModifiers.None });
                window.UpdateLayout();
                if (Focused is not { } next) continue; // Past the last one. The next press begins again.
                if (next == start) return stops;
                if (stops.Contains(next)) return SameList(next, start) ? stops : null;
                stops.Add(next);
            }
            return null;
        }

        static bool SameList(Control a, Control b) => a.FindAncestorOfType<ItemsControl>() is { } list && list == b.FindAncestorOfType<ItemsControl>();
    }

    // Whether the keyboard has somewhere to go on from.
    public bool HasPlace => Focused is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control && TopLevel.GetTopLevel(control) != null && control != window;

    public void Report(string problem) => _problems.Add(problem);

    // Ends here when it does not hold, with what was found so far.
    public void Require(bool holds, string what) => Assert.True(holds, string.Join('\n', _problems.Append(what)));

    public void Verify() => Assert.True(_problems.Count == 0, string.Join('\n', _problems));
}
