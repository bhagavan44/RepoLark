using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RepoLark.Desktop;

// Defining workflows and choosing which repositories follow them.
public partial class WorkflowSetupView : UserControl
{
    // Below this the repositories go under the editor instead of beside it.
    private const double ThreeColumns = 1100;

    public WorkflowSetupView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width >= ThreeColumns);
    }

    internal event Action? DoneRequested;

    private void DoneClicked(object? sender, RoutedEventArgs e) => DoneRequested?.Invoke();

    private void Arrange(bool wide)
    {
        Body.ColumnDefinitions[0].Width = new(wide ? 250 : 220);
        Body.ColumnDefinitions[2].Width = new(wide ? 290 : 0);
        Grid.SetColumn(Assignments, wide ? 2 : 1);
        Grid.SetRow(Assignments, wide ? 0 : 1);
    }
}
