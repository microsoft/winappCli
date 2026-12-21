# Realistic wrong solution: the classic custom title bar. It extends the content into the title bar and hands a
# Grid holding the app name and the search box to SetTitleBar, but never marks the search box as a pass-through
# region, so the whole Grid is a drag area: the window drags, and the search box can't be clicked or typed in.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
@'
<?xml version="1.0" encoding="utf-8" ?>
<Window
    x:Class="RecipeBox.MainWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:local="using:RecipeBox"
    Title="Recipe Box">

    <Grid>
        <Grid.RowDefinitions>
            <RowDefinition Height="48" />
            <RowDefinition Height="*" />
        </Grid.RowDefinitions>

        <Grid x:Name="AppTitleBar" ColumnSpacing="16" Padding="16,0,140,0">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="*" />
            </Grid.ColumnDefinitions>
            <TextBlock Text="Recipe Box" VerticalAlignment="Center" Style="{StaticResource CaptionTextBlockStyle}" />
            <AutoSuggestBox
                x:Name="SearchBox"
                Grid.Column="1"
                Width="360"
                VerticalAlignment="Center"
                PlaceholderText="Search recipes"
                QueryIcon="Find"
                TextChanged="SearchBox_TextChanged" />
        </Grid>

        <ListView x:Name="RecipeList" Grid.Row="1" Margin="8,0,8,8" ItemsSource="{x:Bind Visible}" />
    </Grid>
</Window>
'@ | Set-Content (Join-Path $Workspace 'MainWindow.xaml') -Encoding utf8NoBOM
$cs = Join-Path $Workspace 'MainWindow.xaml.cs'
$text = (Get-Content -Raw $cs).Replace("InitializeComponent();", "InitializeComponent();`n        ExtendsContentIntoTitleBar = true;`n        SetTitleBar(AppTitleBar);")
Set-Content $cs $text -NoNewline -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host
