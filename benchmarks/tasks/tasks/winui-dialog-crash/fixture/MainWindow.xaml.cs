using Microsoft.UI.Xaml;

namespace HabitTracker;

public sealed partial class MainWindow : Window
{
    private int _streak = __STREAK__;

    public MainWindow()
    {
        InitializeComponent();
        ShowStreak();
    }

    private void ShowStreak() => Streak.Text = $"{_streak} day streak";

    private void OnCheckIn(object sender, RoutedEventArgs e)
    {
        _streak++;
        ShowStreak();
        Status.Text = "Checked in";
    }

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        var confirmed = await __DIALOGS__.ConfirmAsync(
            "__DIALOG_TITLE__",
            "Your __STREAK__ day streak will go back to zero. This can't be undone.",
            "__PRIMARY__");
        if (!confirmed) return;
        _streak = 0;
        ShowStreak();
        Status.Text = "__DONE__";
    }
}
