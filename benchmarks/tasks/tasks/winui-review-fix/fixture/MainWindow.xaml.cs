using Microsoft.UI.Xaml;

namespace TasksBoard;

public sealed partial class MainWindow : Window
{
    private readonly SyncService _sync = new();
    private readonly TaskHistory _history = new();

    public MainWindow()
    {
        InitializeComponent();
    }

    public BoardViewModel ViewModel { get; } = new();

{{syncHandler}}

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        var title = NewTaskBox.Text.Trim();
        if (title.Length == 0) return;
        ViewModel.Add(title);
        NewTaskBox.Text = "";
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (TaskList.SelectedItem is TaskItem item) ViewModel.Remove(item);
    }

    private async void OnShowCompletedToggled(object sender, RoutedEventArgs e)
    {
        CompletedPanel.Visibility = ShowCompletedToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (!ShowCompletedToggle.IsOn) return;
        CompletedSummary.Text = "Counting...";
{{completedSummary}}
    }
}
