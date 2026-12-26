using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// Author, dates and path for a search of the whole history.
public partial class SearchFiltersView : UserControl
{
    public SearchFiltersView() => InitializeComponent();

    internal event Action? SearchRequested;

    private void SearchClicked(object? sender, RoutedEventArgs e) => SearchRequested?.Invoke();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.Source is Button) return;
        e.Handled = true;
        SearchRequested?.Invoke();
    }
}
