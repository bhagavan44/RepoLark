using RepoLark.Core;

namespace RepoLark.Desktop;

// Fetching the ticked repositories, after a review of what that contacts.
public partial class MainWindow
{
    private FetchReviewViewModel _fetchReview = null!;

    internal FetchReviewViewModel FetchReview => _fetchReview;

    private void WireFetchReview()
    {
        _fetchReview = new(_state)
        {
            Reader = () => _reader as IRemoteReader,
            Approved = async plans =>
            {
                // Acting on a selection clears it.
                _shell.AllRepositories.ClearSelectionCommand.Execute(null);
                await _work.FetchAsync(plans);
            }
        };
        _work.Remotes = () => _reader as IRemoteReader;
        _work.ReviewAgain = plans =>
        {
            var again = plans.SelectMany(plan => plan.Entries).Where(_state.Repositories.Contains).ToArray();
            foreach (var item in _state.Repositories) item.IsSelected = again.Contains(item);
            return _fetchReview.OpenAsync(again, plans);
        };
        Home.Attach(_work, _fetchReview);
        Home.Fetch.Click += async (_, _) => await _fetchReview.OpenAsync(_shell.AllRepositories.Selected);
        Closed += (_, _) => _fetchReview.CancelCommand.Execute(null);
    }
}
