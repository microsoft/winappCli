using Microsoft.UI.Xaml.Controls;

namespace HabitTracker;

/// <summary>Standard confirmation prompts, so every screen asks the same way.</summary>
internal static class __DIALOGS__
{
    public static async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }
}
