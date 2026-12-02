using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace RecipeBox;

public sealed partial class MainWindow : Window
{
    private static readonly string[] MealTypes = { "All", "Breakfast", "Lunch", "Dinner" };
    private readonly RecipeLibrary _library = new();
    private readonly NutritionClient _nutrition = new();
    private readonly ShoppingList _shopping = new();
    private Recipe? _selected;
    private string _meal = "All";

    public MainWindow()
    {
        InitializeComponent();
{{init}}
        ShowRecipes(_library.All);
    }
@@{handlers

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ShowRecipes(_library.Search(sender.Text, _meal));
    }
@@}
@@{handlers

{{mealHandler}}
@@}
@@{handlers

{{showRecipes}}
@@}
@@{handlers

    private void Select(Recipe recipe)
    {
        _selected = recipe;
        DetailsPanel.Visibility = Visibility.Visible;
        TitleText.Text = recipe.Title;
        AuthorText.Text = string.IsNullOrEmpty(recipe.Author) ? "" : $"From {recipe.Author}";
        FavoriteButton.IsChecked = recipe.IsFavorite;
        IngredientList.ItemsSource = recipe.Ingredients;
        NutritionText.Text = "";
        StatusText.Text = "";
        var photo = _library.PhotoPath(recipe);
        Photo.Source = photo is null ? null : new BitmapImage(new Uri(photo));
        AutomationProperties.SetName(Photo, $"Photo of {recipe.Title}");
        SourceButton.Visibility = string.IsNullOrEmpty(recipe.SourceUrl) ? Visibility.Collapsed : Visibility.Visible;
    }
@@}
@@{handlers

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".recipe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        try
        {
            var recipe = await _library.ImportAsync(file.Path);
            ShowRecipes(_library.Search(SearchBox.Text, _meal));
            Select(recipe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            StatusText.Text = $"Couldn't import {file.Name}: {ex.Message}";
        }
    }
@@}
@@{handlers

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not null) _selected.IsFavorite = FavoriteButton.IsChecked == true;
    }
@@}
@@{handlers

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try
        {
            await _library.DeleteAsync(_selected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Couldn't delete the recipe: {ex.Message}";
            return;
        }
        _selected = null;
        DetailsPanel.Visibility = Visibility.Collapsed;
        ShowRecipes(_library.Search(SearchBox.Text, _meal));
    }
@@}
@@{handlers

{{shoppingHandler}}
@@}
@@{handlers

    private async void OnNutritionClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        try
        {
            var calories = await _nutrition.GetCaloriesAsync(_selected.Ingredients);
            NutritionText.Text = calories is null ? "Add your nutrition service key to look up calories." : $"About {calories} calories per serving";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            NutritionText.Text = $"Couldn't reach the nutrition service: {ex.Message}";
        }
    }
@@}
@@{handlers

{{openSource}}
@@}
@@{handlers

{{help}}
@@}
}
