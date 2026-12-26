using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// The review before the ticked repositories are fetched, and what the progress panel offers for one of them.
public partial class RepositoriesView
{
    internal void Attach(RemoteWorkViewModel work, FetchReviewViewModel review)
    {
        FetchPanel.DataContext = review;
        review.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(FetchReviewViewModel.IsOpen)) return;
            // Nothing behind the panel can be reached with the keyboard while it is open.
            (FetchPanel.IsVisible, Page.IsEnabled, Work.IsEnabled) = (review.IsOpen, !review.IsOpen, !review.IsOpen);
            if (review.IsOpen)
            {
                FetchPanel.UpdateLayout(); // The first time, its controls are not there to take the focus until then.
                FetchPanel.List.Focus(NavigationMethod.Tab);
            }
            else Fetch.Focus();
        };
        // What runs is the next thing to look at, and the button that started it is gone.
        work.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(RemoteWorkViewModel.IsOpen) or nameof(RemoteWorkViewModel.IsRunning))
                || !work.IsOpen || !work.IsRunning || !work.IsChosen) return;
            Work.UpdateLayout();
            WorkScroller.Focus();
        };
    }

    private void OpenRow(object? sender, RoutedEventArgs e) => OpenRequested?.Invoke(((WorkRow)((Control)sender!).DataContext!).Item);

    private void StopRow(object? sender, RoutedEventArgs e) =>
        ((RemoteWorkViewModel)Work.DataContext!).StopRow((WorkRow)((Control)sender!).DataContext!);
}
