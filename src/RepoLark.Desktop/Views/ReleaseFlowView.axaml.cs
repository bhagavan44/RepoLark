using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

public partial class ReleaseFlowView : UserControl
{
    private ReleaseDetails? _shown;

    public ReleaseFlowView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width >= 1100);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ReleaseFlowViewModel model)
                model.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ReleaseFlowViewModel.SelectedTab)) Scroller.ScrollToHome();
                    if (e.PropertyName == nameof(ReleaseFlowViewModel.Details)) Follow(model.Details);
                };
        };
    }

    // Asks for the Workflows screen, with the workflow to show or null.
    internal event Action<string?>? SetUpRequested;

    private ReleaseFlowViewModel Model => (ReleaseFlowViewModel)DataContext!;

    // The side panel goes under the tables when there is no room beside them.
    private void Arrange(bool wide)
    {
        Grid.SetColumn(Aside, wide ? 1 : 0);
        Grid.SetRow(Aside, wide ? 0 : 1);
        Grid.SetColumnSpan(Aside, wide ? 1 : 2);
        Aside.Width = wide ? 340 : double.NaN;
        Body.ColumnSpacing = wide ? 20 : 0;
    }

    // A table too wide for the page scrolls sideways at its least width. Otherwise it takes the width it is
    // given: offering it unlimited width would lay its text out in no width at all.
    private void TableSized(object? sender, SizeChangedEventArgs e)
    {
        var scroller = (ScrollViewer)sender!;
        if (scroller.Content is not Control content || scroller.DataContext is not ReleaseGroup group) return;
        var narrow = e.NewSize.Width < group.MinWidth;
        content.Width = narrow ? group.MinWidth : double.NaN;
        scroller.HorizontalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    // The error control takes its text from code.
    private void Follow(ReleaseDetails? details)
    {
        if (_shown != null) _shown.PropertyChanged -= DetailsChanged;
        _shown = details;
        if (details != null) details.PropertyChanged += DetailsChanged;
        ShowProblem();
    }

    private void DetailsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReleaseDetails.Problem) or nameof(ReleaseDetails.ProblemDetail)) ShowProblem();
    }

    private void ShowProblem()
    {
        Problem.Text = _shown?.Problem;
        Problem.Detail = _shown?.ProblemDetail;
    }

    private void CountClicked(object? sender, RoutedEventArgs e)
    {
        Model.Select((CountCell)((Control)sender!).DataContext!);
        ShowAside();
    }

    private void FlagClicked(object? sender, RoutedEventArgs e)
    {
        Model.SelectMissing((NameCell)((Control)sender!).DataContext!);
        ShowAside();
    }

    private void ShowAside()
    {
        // Under the tables, the panel can be out of sight. It is laid out first, so all of it comes into view.
        if (Grid.GetRow(Aside) != 1) return;
        UpdateLayout();
        Aside.BringIntoView();
    }

    private async void FetchClicked(object? sender, RoutedEventArgs e) =>
        await Model.FetchAsync(((ReleaseRow)((Control)sender!).DataContext!).Item);

    private async void FetchAllClicked(object? sender, RoutedEventArgs e) => await Model.FetchAllAsync();

    private void EditClicked(object? sender, RoutedEventArgs e) =>
        SetUpRequested?.Invoke(((ReleaseGroup)((Control)sender!).DataContext!).Id);

    private void SetUpClicked(object? sender, RoutedEventArgs e) => SetUpRequested?.Invoke(null);
    private void ActClicked(object? sender, RoutedEventArgs e) => Model.ActCommand.Execute(null);
    private void CopyClicked(object? sender, RoutedEventArgs e) => Model.CopyCommand.Execute(null);
    private void ConfirmClicked(object? sender, RoutedEventArgs e) => Model.ConfirmCommand.Execute(null);
    private void CancelClicked(object? sender, RoutedEventArgs e) => Model.CancelMergeCommand.Execute(null);
    private void SkipClicked(object? sender, RoutedEventArgs e) =>
        Model.NotNeededCommand.Execute((PendingRow)((Control)sender!).DataContext!);
    private void UndoSkipClicked(object? sender, RoutedEventArgs e) => Model.UndoNotNeededCommand.Execute(null);
    private void CancelPickClicked(object? sender, RoutedEventArgs e) => Model.CancelPickCommand.Execute(null);
    private void PickClicked(object? sender, RoutedEventArgs e) => Model.PickCommand.Execute(null);

    private void StartPickClicked(object? sender, RoutedEventArgs e)
    {
        Model.StartPickCommand.Execute(null);
        // The name is ready to be typed over.
        UpdateLayout();
        BranchName.SelectAll();
        BranchName.Focus();
    }

    private void BranchNameKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Model.PickCommand.Execute(null);
        else if (e.Key == Key.Escape) Model.CancelPickCommand.Execute(null);
        else return;
        e.Handled = true;
    }
}
