using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FieldNotes;

public sealed class Note
{
    public string Text { get; set; } = "";

    // List items read their accessible name from ToString.
    public override string ToString() => Text;
}

public sealed partial class MainWindow : Window
{
    private static readonly string NotesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FieldNotes", "notes.json");

    public ObservableCollection<Note> Notes { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        RootGrid.DataContext = this;
        Notes.CollectionChanged += (_, _) => UpdateEmptyState();
        _ = LoadAsync();
    }

    private bool _loading;

    private async Task LoadAsync()
    {
        _loading = true;
        ErrorBar.IsOpen = false;
        LoadingPanel.Visibility = Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
        Notes.Clear();
        try
        {
            await Task.Delay(800);
            if (File.Exists(NotesPath))
            {
                var json = await File.ReadAllTextAsync(NotesPath);
                foreach (var n in JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>()) Notes.Add(new Note { Text = n });
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            ErrorBar.Message = $"{NotesPath} is damaged or locked ({ex.GetType().Name}). Fix or delete it, then try again.";
            ErrorBar.IsOpen = true;
        }
        finally
        {
            _loading = false;
            LoadingPanel.Visibility = Visibility.Collapsed;
            UpdateEmptyState();
        }
    }

    private void UpdateEmptyState() =>
        EmptyText.Visibility = !_loading && !ErrorBar.IsOpen && Notes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NotesPath)!);
            File.WriteAllText(NotesPath, JsonSerializer.Serialize(Notes.Select(n => n.Text).ToArray()));
            StatusText.Text = $"Saved {Notes.Count} note(s).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"Couldn't save your notes: {ex.Message}");
        }
    }

    internal void ShowError(string message)
    {
        ErrorBar.Title = "Something went wrong";
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void AddNote()
    {
        var text = NewNoteBox.Text.Trim();
        if (text.Length == 0) { StatusText.Text = "Write something first."; return; }
        Notes.Insert(0, new Note { Text = text });
        NewNoteBox.Text = "";
        Save();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddNote();

    private void NewNoteBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { AddNote(); e.Handled = true; }
    }

    private void ReloadButton_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Note note) { Notes.Remove(note); Save(); }
    }

    internal void OpenFile(string path)
    {
        try
        {
            OpenedFileText.Text = File.ReadAllText(path);
            OpenedFileName.Text = $"Opened {Path.GetFileName(path)}";
            Title = $"{Path.GetFileName(path)} - Field Notes";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"Couldn't open {path}: {ex.Message}");
        }
    }

    internal void AddDownload(string name)
    {
        DownloadsList.Items.Insert(0, name);
    }
}
