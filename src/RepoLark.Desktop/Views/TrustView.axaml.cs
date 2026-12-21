using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// Asks before Git runs in a folder for the first time.
public partial class TrustView : UserControl
{
    public TrustView() => InitializeComponent();

    public event EventHandler? Approved;
    public event EventHandler? Dismissed;

    internal string? Folder
    {
        get => Candidate.Text;
        set => Candidate.Text = value;
    }

    private void Approve(object? sender, RoutedEventArgs e) => Approved?.Invoke(this, EventArgs.Empty);

    private void Dismiss(object? sender, RoutedEventArgs e) => Dismissed?.Invoke(this, EventArgs.Empty);
}
