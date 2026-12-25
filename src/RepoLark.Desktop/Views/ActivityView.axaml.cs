using Avalonia.Controls;

namespace RepoLark.Desktop;

// The list that opens from the status bar. Escape closes it, as it does every flyout.
public partial class ActivityView : UserControl
{
    public ActivityView() => InitializeComponent();
}
