using System.Collections.ObjectModel;
using System.ComponentModel;

namespace TasksBoard;

public sealed record TaskItem(string Title, DateTime Due);

public sealed class BoardViewModel : INotifyPropertyChanged
{
    public BoardViewModel()
    {
        var today = DateTime.Today;
        Tasks.Add(new TaskItem("__T1__", today));
        Tasks.Add(new TaskItem("__T2__", today));
        Tasks.Add(new TaskItem("__T3__", today.AddDays(3)));
        Tasks.Add(new TaskItem("__T4__", today.AddDays(5)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

{{tasksProperty}}

{{addMethod}}

    public void Remove(TaskItem item) => Tasks.Remove(item);

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
