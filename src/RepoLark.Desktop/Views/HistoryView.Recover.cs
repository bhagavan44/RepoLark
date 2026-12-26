using Avalonia.Interactivity;
using RepoLark.Core;

namespace RepoLark.Desktop;

// Recovering commits, in the place of the commit list and with the same details beside it.
public partial class HistoryView
{
    internal bool Recovering { get; private set; }

    // Whether there is anything to recover from.
    internal bool CanRecover
    {
        get;
        set
        {
            field = value;
            RecoverLink.IsVisible = value && !Recovering;
        }
    }

    internal event Action? RecoverRequested;
    internal event Action? RecoverClosed;

    private void RecoverClicked(object? sender, RoutedEventArgs e) => RecoverRequested?.Invoke();

    internal void OpenRecover()
    {
        Recovering = true;
        ShowList(true);
        Back.Content = "← Recover";
        UpdateLayout(); // The first time, it is not on screen to take the focus until then.
        Recover.FocusList();
    }

    internal void CloseRecover()
    {
        if (!Recovering) return;
        Recovering = false;
        Recover.Deselect();
        Recover.Problem.Text = null;
        Back.Content = "← History";
        ClosePreview();
        RecoverClosed?.Invoke();
    }

    // Opens a commit beside the list, compared with the one the user is on. Without that, against its own parent.
    internal void Preview(Commit commit, Commit? head)
    {
        ComparisonBase = head;
        CommitSelected?.Invoke(commit);
    }

    internal void ClosePreview()
    {
        Details.Hide();
        Problem.Text = null;
        FitPanes();
    }

    private void FitRecover(bool reading)
    {
        Recover.IsVisible = Recovering && !reading;
        RecoverLink.IsVisible = CanRecover && !Recovering;
        if (!Recovering) return;
        Browser.IsVisible = false;
        Back.Content = "← Recover";
    }
}
