using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Playlist;

public sealed partial class MainWindow : Window
{
    private const string PlaylistName = "__PLAYLIST__";

    // The playlist as saved. Songs is the copy the list shows.
    private readonly List<string> _playlist = new()
    {
__SONGS__
    };

    public MainWindow()
    {
        Songs = new ObservableCollection<string>(_playlist);
        InitializeComponent();
        PlaylistTitle.Text = PlaylistName;
        UpdateCount();
    }

    public ObservableCollection<string> Songs { get; }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveButton.IsEnabled = SongList.SelectedItem is string;

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (SongList.SelectedItem is not string song) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "__DIALOG_TITLE__",
            Content = $"Remove '{song}' from {PlaylistName}?",
            PrimaryButtonText = "__PRIMARY__",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;
        _playlist.Remove(song);
        Songs.Remove(song);
        UpdateCount();
    }

    private void UpdateCount() =>
        SongCountText.Text = _playlist.Count == 1 ? "1 song" : $"{_playlist.Count} songs";
}
